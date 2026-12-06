using System.Globalization;
using System.Text.Json;
using Enkidu.Contracts;

namespace Enkidu.Core.Models;

/// <summary>Reads OpenRouter's list of models, which is public and needs no key.</summary>
/// <param name="http">Sends the request.</param>
/// <param name="address">The base address of the API.</param>
/// <param name="timeLimit">How long the list may take. Fifteen seconds when not given.</param>
public sealed class OpenRouterCatalog(HttpClient http, Uri address, TimeSpan? timeLimit = null)
{
    private const decimal TokensPerMillion = 1_000_000m;

    private readonly Uri _models = new(address.AbsoluteUri.TrimEnd('/') + "/models");

    private readonly TimeSpan _timeLimit = timeLimit ?? TimeSpan.FromSeconds(15);

    /// <exception cref="HttpRequestException">The list could not be had.</exception>
    /// <exception cref="JsonException">The answer was not the list.</exception>
    public async Task<IReadOnlyList<CatalogEntry>> FetchAsync(CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_timeLimit);
        using var response = await http.GetAsync(_models, limit.Token);
        response.EnsureSuccessStatusCode();
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(limit.Token), cancellationToken: limit.Token);
        return [.. document.RootElement.GetProperty("data").EnumerateArray().Select(Entry).OfType<CatalogEntry>()];
    }

    // An entry that cannot be read is left out and does not spoil the others.
    private static CatalogEntry? Entry(JsonElement model)
    {
        if (Text(model, "id") is not { Length: > 0 } id)
        {
            return null;
        }

        var tools = model.TryGetProperty("supported_parameters", out var parameters)
            && parameters.ValueKind == JsonValueKind.Array
            && parameters.EnumerateArray().Any(parameter => parameter.ValueKind == JsonValueKind.String && parameter.GetString() == "tools");
        var pricing = model.TryGetProperty("pricing", out var prices) && prices.ValueKind == JsonValueKind.Object ? prices : default;
        var context = model.TryGetProperty("context_length", out var length) && length.ValueKind == JsonValueKind.Number && length.TryGetInt32(out var tokens)
            ? tokens
            : (int?)null;
        var info = new ModelInfo(
            $"{OpenRouterModel.ProviderName}:{id}",
            OpenRouterModel.ProviderName,
            Text(model, "name") ?? id,
            context,
            Price(pricing, "prompt"),
            Price(pricing, "completion"),
            Reasoning(model),
            Available: false,
            AcceptsImages: AcceptsImages(model));
        return new CatalogEntry(info, tools);
    }

    private static bool AcceptsImages(JsonElement model) =>
        model.TryGetProperty("architecture", out var architecture)
        && architecture.ValueKind == JsonValueKind.Object
        && architecture.TryGetProperty("input_modalities", out var inputs)
        && inputs.ValueKind == JsonValueKind.Array
        && inputs.EnumerateArray().Any(input => input.ValueKind == JsonValueKind.String && input.GetString() == "image");

    private static ReasoningSupport Reasoning(JsonElement model)
    {
        if (!model.TryGetProperty("reasoning", out var reasoning) || reasoning.ValueKind != JsonValueKind.Object)
        {
            return new ReasoningSupport(Mandatory: false, [], null);
        }

        var offered = new HashSet<string>();
        if (reasoning.TryGetProperty("supported_efforts", out var efforts) && efforts.ValueKind == JsonValueKind.Array)
        {
            foreach (var effort in efforts.EnumerateArray().Where(effort => effort.ValueKind == JsonValueKind.String))
            {
                if (Level(effort.GetString()) is { } level)
                {
                    offered.Add(level);
                }
            }
        }

        var mandatory = reasoning.TryGetProperty("mandatory", out var must) && must.ValueKind == JsonValueKind.True;
        return new ReasoningSupport(
            mandatory,
            [.. ReasoningLevels.All.Where(offered.Contains)],
            Level(Text(reasoning, "default_effort")));
    }

    // OpenRouter calls "off" none. A level this program has no name for is not offered.
    private static string? Level(string? effort) => effort switch
    {
        "none" => ReasoningLevels.Off,
        not null when ReasoningLevels.All.Contains(effort) && effort != ReasoningLevels.Off => effort,
        _ => null,
    };

    // Prices come as dollars per token in text; a negative one means that the price varies.
    private static decimal? Price(JsonElement pricing, string name) =>
        pricing.ValueKind == JsonValueKind.Object
        && Text(pricing, name) is { } text
        && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var perToken)
        && perToken >= 0
            ? perToken * TokensPerMillion
            : null;

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
