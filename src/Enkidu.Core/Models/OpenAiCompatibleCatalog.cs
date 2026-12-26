using System.Net.Http.Headers;
using System.Text.Json;
using Enkidu.Contracts;

namespace Enkidu.Core.Models;

/// <summary>
/// Reads the ids of the models of a provider asked over the OpenAI API. Such a list says nothing of the size of a model's
/// context, its price or what it takes in, so a model is listed by its id alone.
/// </summary>
/// <param name="http">Sends the request.</param>
/// <param name="provider">The provider.</param>
/// <param name="address">The base address of the API.</param>
/// <param name="apiKey">Looks up the key as it is set now; never asked for a provider that needs none.</param>
/// <param name="timeLimit">
/// How long the list may take. When not given: a second for a provider that needs no key and is at a numbered address of
/// this computer, which answers at once or is not there, and fifteen seconds for any other.
/// </param>
public sealed class OpenAiCompatibleCatalog(
    HttpClient http, ProviderEntry provider, Uri address, Func<string?> apiKey, TimeSpan? timeLimit = null)
{
    // Lists of these providers also hold models that do not chat, which would only be chosen by mistake.
    private static readonly string[] NotChat =
        ["embed", "whisper", "tts", "transcribe", "moderation", "dall-e", "image", "imagen", "veo", "rerank"];

    private readonly Uri _models = new(address.AbsoluteUri.TrimEnd('/') + "/models");

    private readonly TimeSpan _timeLimit = timeLimit ?? (provider.KeyName is null && address.IsLoopback
        && address.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6 ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(15));

    /// <exception cref="HttpRequestException">The list could not be had.</exception>
    /// <exception cref="JsonException">The answer was not the list.</exception>
    public async Task<IReadOnlyList<CatalogEntry>> FetchAsync(CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_timeLimit);
        using var request = new HttpRequestMessage(HttpMethod.Get, _models);
        if (OpenAiCompatibleModel.RequireKey(provider, apiKey, "secrets.env") is { } key)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        using var response = await http.SendAsync(request, limit.Token);
        response.EnsureSuccessStatusCode();
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(limit.Token), cancellationToken: limit.Token);
        return [.. document.RootElement.GetProperty("data").EnumerateArray().Select(Entry).OfType<CatalogEntry>()];
    }

    // An entry that cannot be read is left out and does not spoil the others.
    private CatalogEntry? Entry(JsonElement model)
    {
        if (!model.TryGetProperty("id", out var value) || value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 } listed)
        {
            return null;
        }

        var id = provider.IdPrefix is { } prefix && listed.StartsWith(prefix, StringComparison.Ordinal) ? listed[prefix.Length..] : listed;
        if (NotChat.Any(word => id.Contains(word, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        // Whether it takes tools or images is not said, and it is left to the model to refuse what it cannot do.
        var info = new ModelInfo(
            $"{provider.Name}:{id}",
            provider.Name,
            id,
            ContextLength: null,
            PromptPrice: null,
            CompletionPrice: null,
            new ReasoningSupport(Mandatory: false, [], null),
            Available: false,
            AcceptsImages: true);
        return new CatalogEntry(info, SupportsTools: true);
    }
}
