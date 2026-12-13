using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Enkidu.Contracts;

namespace Enkidu.Core.Models;

/// <summary>A page a search found. The same whichever service did the searching.</summary>
/// <param name="Excerpt">The part of the page the search kept.</param>
public sealed record SearchResult(string Title, string Url, string Excerpt);

/// <summary>What a search found, and what the model that carried it used.</summary>
/// <param name="Model">The model that carried the request, as <c>provider:model</c>.</param>
/// <param name="Usage">Null when OpenRouter reported none.</param>
public sealed record SearchAnswer(IReadOnlyList<SearchResult> Results, string Model, ModelUsage? Usage);

/// <summary>Searches the web through OpenRouter's <c>web</c> plugin, which a cheap model's request carries.</summary>
/// <param name="http">Sends the request.</param>
/// <param name="address">The base address of the API.</param>
/// <param name="apiKey">Looks up the key as it is set now.</param>
/// <param name="secretsFile">Where a user is told to put a missing key.</param>
/// <param name="model">The model that carries the request, as OpenRouter names it. Its own answer is thrown away.</param>
/// <param name="skipReasoning">Whether to ask the model not to reason, which it would be paid for.</param>
/// <param name="timeLimit">How long a search may take. A minute when not given.</param>
public sealed class OpenRouterSearch(
    HttpClient http,
    Uri address,
    Func<string?> apiKey,
    string secretsFile,
    string model,
    bool skipReasoning,
    TimeSpan? timeLimit = null)
{
    // The plugin searches for the last user message as it is, and the answer is not wanted, only what was found.
    private const string Instruction = "Reply with the single word OK.";

    private const int AnswerTokens = 16;

    private readonly TimeSpan _timeLimit = timeLimit ?? TimeSpan.FromSeconds(60);

    private readonly Uri _completions = new(address.AbsoluteUri.TrimEnd('/') + "/chat/completions");

    /// <exception cref="ModelException">The search could not be made.</exception>
    public async Task<SearchAnswer> SearchAsync(string query, int maxResults, CancellationToken cancellationToken)
    {
        var key = OpenAiCompatibleModel.RequireKey(ProviderTable.OpenRouter, apiKey, secretsFile)!;
        var body = new SearchRequest(
            model,
            [new WireMessage("system", Instruction, null, null), new WireMessage("user", query, null, null)],
            [new WirePlugin("web", maxResults)],
            AnswerTokens)
        {
            Reasoning = skipReasoning ? new WireReasoning("none") : null,
        };
        using var message = new HttpRequestMessage(HttpMethod.Post, _completions)
        {
            Content = JsonContent.Create(body, OpenRouterJson.Default.SearchRequest),
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_timeLimit);
        try
        {
            using var response = await http.SendAsync(message, limit.Token);
            if (!response.IsSuccessStatusCode)
            {
                throw await OpenAiCompatibleModel.RefusalAsync(ProviderTable.OpenRouter, response, limit.Token);
            }

            var answer = await ReadAsync(response, limit.Token);
            if (answer.Error is { } error)
            {
                throw OpenAiCompatibleModel.Failure(ProviderTable.OpenRouter, error.Code.ValueKind == JsonValueKind.Number ? error.Code.GetInt32() : 500, error.Message);
            }

            return new SearchAnswer(
                [.. FoundIn(answer).Take(maxResults)], $"{ProviderTable.OpenRouterName}:{model}", answer.Usage?.ToModelUsage());
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            throw new ModelException(
                TurnErrorCodes.ProviderUnreachable, $"OpenRouter at {_completions.Host} could not be reached.", innerException: exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ModelException(
                TurnErrorCodes.ProviderTimeout, $"OpenRouter sent no results in {_timeLimit.TotalSeconds:0.##} seconds.", innerException: exception);
        }
    }

    private static async Task<SearchResponse> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync(OpenRouterJson.Default.SearchResponse, cancellationToken)
                ?? throw new ModelException(TurnErrorCodes.ProviderError, "OpenRouter sent an empty answer.");
        }
        catch (JsonException exception)
        {
            throw new ModelException(
                TurnErrorCodes.ProviderError, "OpenRouter sent an answer that could not be read.", innerException: exception);
        }
    }

    private static IEnumerable<SearchResult> FoundIn(SearchResponse answer) =>
        (answer.Choices?.FirstOrDefault()?.Message?.Annotations ?? [])
            .Where(note => note is { Type: "url_citation", UrlCitation.Url: { Length: > 0 } })
            .Select(note => note.UrlCitation!)
            .DistinctBy(page => page.Url)
            .Select(page => new SearchResult(page.Title ?? "", page.Url!, page.Content ?? ""));
}
