using System.Text.Json;
using Enkidu.Contracts;

namespace Enkidu.Core.Models;

/// <summary>Reads the models Anthropic's API serves to the user's key, with the context and abilities it says each has.</summary>
/// <param name="http">Sends the request.</param>
/// <param name="address">The base address of the API.</param>
/// <param name="apiKey">Looks up the key as it is set now.</param>
/// <param name="timeLimit">How long the list may take. Fifteen seconds when not given.</param>
public sealed class AnthropicCatalog(HttpClient http, Uri address, Func<string?> apiKey, TimeSpan? timeLimit = null)
{
    // As many as one page may hold, which is more than there are.
    private readonly Uri _models = new(address.AbsoluteUri.TrimEnd('/') + "/models?limit=1000");

    private readonly TimeSpan _timeLimit = timeLimit ?? TimeSpan.FromSeconds(15);

    /// <exception cref="HttpRequestException">The list could not be had.</exception>
    /// <exception cref="JsonException">The answer was not the list.</exception>
    public async Task<IReadOnlyList<CatalogEntry>> FetchAsync(CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_timeLimit);
        using var request = new HttpRequestMessage(HttpMethod.Get, _models);
        request.Headers.Add("x-api-key", apiKey() ?? "");
        request.Headers.Add("anthropic-version", AnthropicModel.ApiVersion);
        using var response = await http.SendAsync(request, limit.Token);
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

        var prices = AnthropicPrices.Find(id);
        var context = model.TryGetProperty("max_input_tokens", out var length) && length.ValueKind == JsonValueKind.Number && length.TryGetInt32(out var tokens)
            ? tokens
            : (int?)null;
        var capabilities = model.TryGetProperty("capabilities", out var found) ? found : default;
        var info = new ModelInfo(
            $"{ProviderTable.AnthropicName}:{id}",
            ProviderTable.AnthropicName,
            Text(model, "display_name") ?? id,
            context,
            (decimal?)prices?.Input,
            (decimal?)prices?.Output,
            new ReasoningSupport(Mandatory: false, Levels(capabilities), null),
            Available: false,
            AcceptsImages: Supported(capabilities, "image_input"));
        return new CatalogEntry(info, SupportsTools: true);
    }

    // What the model takes as an effort is what it takes as a level. Off is not one of them: a model is asked to think, or left to itself.
    private static IReadOnlyList<string> Levels(JsonElement capabilities) =>
        capabilities.ValueKind == JsonValueKind.Object && capabilities.TryGetProperty("effort", out var effort)
            ? [.. ReasoningLevels.All.Where(level => level != ReasoningLevels.Off && Supported(effort, level))]
            : [];

    private static bool Supported(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object
        && parent.TryGetProperty(name, out var leaf)
        && leaf.ValueKind == JsonValueKind.Object
        && leaf.TryGetProperty("supported", out var supported)
        && supported.ValueKind == JsonValueKind.True;

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
