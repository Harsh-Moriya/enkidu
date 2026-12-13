using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Enkidu.Contracts;

namespace Enkidu.Core.Models;

/// <summary>Models of a provider that is asked over the streaming chat completions API of OpenAI, which many serve.</summary>
/// <param name="http">Sends the requests; its own timeout must be off, as replies can stream for long.</param>
/// <param name="provider">The provider, and what is particular about it.</param>
/// <param name="address">The base address of the API.</param>
/// <param name="apiKey">Looks up the key as it is set now; never asked for a provider that needs none.</param>
/// <param name="secretsFile">Where a user is told to put a missing key.</param>
/// <param name="time">Times the waits between attempts.</param>
/// <param name="silenceLimit">How long to wait for the next event before giving a reply up.</param>
public sealed class OpenAiCompatibleModel(
    HttpClient http,
    ProviderEntry provider,
    Uri address,
    Func<string?> apiKey,
    string secretsFile,
    TimeProvider time,
    TimeSpan? silenceLimit = null) : IChatModel
{
    private const int ProviderMessageLength = 300;

    private readonly ProviderCall _call = new(http, provider, time, silenceLimit);

    private readonly Uri _completions = new(address.AbsoluteUri.TrimEnd('/') + "/chat/completions");

    private static OpenRouterJson Json => OpenRouterJson.Default;

    public async IAsyncEnumerable<ModelOutput> ReplyAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var key = RequireKey(provider, apiKey, secretsFile);
        await foreach (var output in _call.ReplyAsync(token => AttemptAsync(key, request, token), cancellationToken))
        {
            yield return output;
        }
    }

    /// <returns>The key, or null for a provider that needs none.</returns>
    /// <exception cref="ModelException">There is no key, or what is there is not one.</exception>
    internal static string? RequireKey(ProviderEntry provider, Func<string?> apiKey, string secretsFile)
    {
        if (provider.KeyName is not { } keyName)
        {
            return null;
        }

        var key = apiKey() ?? throw new ModelException(
            TurnErrorCodes.MissingApiKey,
            $"There is no {provider.Display} API key. Run \"enkidu providers add {provider.Name}\" to store one in {secretsFile}, "
            + $"or set the environment variable {keyName} and restart the service.");

        // Common in files of this kind, and otherwise reported by the provider only as a refused key.
        if (key[0] is '"' or '\'')
        {
            throw new ModelException(TurnErrorCodes.ProviderAuth, $"{keyName} is wrapped in quotes. Write it without them.");
        }

        // The HTTP stack's own complaint about such a value can quote it, and so put the key in the log.
        return key.All(c => c is > ' ' and <= '~')
            ? key
            : throw new ModelException(
                TurnErrorCodes.ProviderAuth, $"{keyName} holds spaces or other characters that no key has.");
    }

    private async IAsyncEnumerable<ModelOutput> AttemptAsync(
        string? key,
        ModelRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var silence = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var response = await SendAsync(key, request, silence, cancellationToken);
        await using var events = SseParser
            .Create(await response.Content.ReadAsStreamAsync(silence.Token))
            .EnumerateAsync(silence.Token)
            .GetAsyncEnumerator(silence.Token);

        var calls = new SortedDictionary<int, PendingCall>();
        string? finishReason = null;
        ModelUsage? usage = null;
        while (await _call.NextAsync(events, finishReason is not null, silence, cancellationToken) is { } data && data != "[DONE]")
        {
            var chunk = Parse(data);
            var choice = chunk.Choices is [var first, ..] ? first : null;
            if ((chunk.Error ?? choice?.Error) is { } error)
            {
                throw Failure(provider, error.Code.ValueKind == JsonValueKind.Number ? error.Code.GetInt32() : 500, error.Message);
            }

            if (chunk.Usage is { } counted)
            {
                usage = counted.ToModelUsage();
            }

            if (choice?.Delta?.Content is { Length: > 0 } text)
            {
                yield return new ReplyText(text);
            }

            // A call arrives in fragments, matched by its position among the reply's calls. A provider that gives every call the
            // same position is told by the id: a fragment with another id than the call it would join starts a call of its own.
            foreach (var fragment in choice?.Delta?.ToolCalls ?? [])
            {
                var position = fragment.Index;
                if (calls.TryGetValue(position, out var joined)
                    && fragment.Id is { Length: > 0 } id && joined.Id.Length > 0 && id != joined.Id)
                {
                    position = calls.Keys.Max() + 1;
                }

                if (!calls.TryGetValue(position, out var call))
                {
                    calls[position] = call = new PendingCall();
                }

                call.Id = fragment.Id ?? call.Id;
                call.Name = fragment.Function?.Name ?? call.Name;
                call.Arguments.Append(fragment.Function?.Arguments);
            }

            finishReason = choice?.FinishReason ?? finishReason;
        }

        // Without a reason for stopping, what arrived may be only the start of the reply.
        if (finishReason is null or "error")
        {
            throw ProviderCall.Unreachable($"The connection to {provider.Display} ended before the reply did.", null);
        }

        // A call needs an id for its answer to be matched to it, and a provider may send none.
        var number = 0;
        foreach (var call in calls.Values)
        {
            number++;
            yield return new ReplyToolCall(new ToolCall(call.Id.Length > 0 ? call.Id : $"call_{number}", call.Name, call.Arguments.ToString()));
        }

        yield return new ReplyEnd(finishReason, usage);
    }

    private Task<HttpResponseMessage> SendAsync(
        string? key, ModelRequest request, CancellationTokenSource silence, CancellationToken cancellationToken)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, _completions)
        {
            Content = JsonContent.Create(Body(request), Json.CompletionRequest),
        };
        if (key is not null)
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        return _call.SendAsync(message, silence, cancellationToken);
    }

    private CompletionRequest Body(ModelRequest request)
    {
        var messages = new List<WireMessage>();
        if (request.SystemPrompt is { } prompt)
        {
            messages.Add(new WireMessage("system", prompt, null, null));
        }

        // Many models refuse images inside a tool message, so what tools returned follows the run of tool messages as one user message.
        var shown = new List<ModelImage>();
        foreach (var message in request.Messages)
        {
            if (message.Role != MessageRoles.Tool && shown.Count > 0)
            {
                messages.Add(ShownByTools(shown));
            }

            messages.Add(new WireMessage(
                message.Role,
                message.Role == MessageRoles.Tool ? message.Content : ContentOf(message),
                message.ToolCalls.Count == 0
                    ? null
                    : [.. message.ToolCalls.Select(call => new WireToolCall(call.Id, "function", new WireCall(call.Name, call.Arguments)))],
                message.ToolCallId));
            if (message.Role == MessageRoles.Tool)
            {
                shown.AddRange(message.Images);
            }
        }

        if (shown.Count > 0)
        {
            messages.Add(ShownByTools(shown));
        }

        if (request.Cache && provider.OpenRouterExtensions && NeedsBreakpoints(request.Model))
        {
            MarkBreakpoints(messages);
        }

        return new CompletionRequest(
            request.Model,
            messages,
            request.Tools.Count == 0
                ? null
                : [.. request.Tools.Select(tool => new WireTool("function", new WireFunction(tool.Name, tool.Description, tool.Parameters)))],
            Stream: true)
        {
            Reasoning = provider.OpenRouterExtensions && Effort(request) is { } level ? new WireReasoning(level) : null,
            ReasoningEffort = !provider.OpenRouterExtensions && provider.ReasoningEffort ? Effort(request) : null,
            StreamOptions = provider.OpenRouterExtensions ? null : new WireStreamOptions(IncludeUsage: true),
        };
    }

    // What providers call no reasoning at all is none.
    private static string? Effort(ModelRequest request) =>
        request.Reasoning is { } level ? level == ReasoningLevels.Off ? "none" : level : null;

    // Anthropic's models read from a cache only where a request marks the end of what to keep. The others cache by themselves,
    // and their requests stay as they are: Gemini's cost about five times more per call with the marks than without them.
    private static bool NeedsBreakpoints(string model) => model.StartsWith("anthropic/", StringComparison.Ordinal);

    // The system message ends what stays the same from one reply to the next, with the tools that come before it. The last
    // message ends what the next step has already been sent, so that it reads all of it and keeps only what it adds.
    private static void MarkBreakpoints(List<WireMessage> messages)
    {
        var first = messages.Count > 0 && messages[0].Role == "system" ? 1 : 0;
        if (first == 1 && TryMark(messages[0]) is { } system)
        {
            messages[0] = system;
        }

        for (var index = messages.Count - 1; index >= first; index--)
        {
            if (TryMark(messages[index]) is { } marked)
            {
                messages[index] = marked;
                return;
            }
        }
    }

    // The mark goes on the last part of the message, which then has to be a list of parts. An empty text cannot carry one.
    private static WireMessage? TryMark(WireMessage message)
    {
        JsonArray parts;
        if (message.Content is JsonArray existing)
        {
            parts = JsonNode.Parse(existing.ToJsonString())!.AsArray();
        }
        else if (message.Content.GetValue<string>() is { Length: > 0 } text)
        {
            parts = [new JsonObject { ["type"] = "text", ["text"] = text }];
        }
        else
        {
            return null;
        }

        parts[^1]!["cache_control"] = new JsonObject { ["type"] = "ephemeral" };
        return message with { Content = parts };
    }

    private static WireMessage ShownByTools(List<ModelImage> shown)
    {
        var message = new WireMessage(
            MessageRoles.User, ContentOf("The images returned by the tool calls above, in order.", shown), null, null);
        shown.Clear();
        return message;
    }

    // Text goes as it is. A message with images is a list of parts, the words first, with each image as a data URL.
    private static JsonNode ContentOf(ModelMessage message) => ContentOf(message.Content, message.Images);

    private static JsonNode ContentOf(string text, IReadOnlyList<ModelImage> images)
    {
        if (images.Count == 0)
        {
            return text;
        }

        var parts = new JsonArray();
        if (text.Length > 0)
        {
            parts.Add(new JsonObject { ["type"] = "text", ["text"] = text });
        }

        foreach (var image in images)
        {
            parts.Add(new JsonObject
            {
                ["type"] = "image_url",
                ["image_url"] = new JsonObject { ["url"] = $"data:{image.MediaType};base64,{Convert.ToBase64String(image.Read())}" },
            });
        }

        return parts;
    }

    private CompletionChunk Parse(string data)
    {
        try
        {
            return JsonSerializer.Deserialize(data, Json.CompletionChunk)
                ?? throw new ModelException(TurnErrorCodes.ProviderError, $"{provider.Display} sent an empty event.");
        }
        catch (JsonException exception)
        {
            throw new ModelException(
                TurnErrorCodes.ProviderError, $"{provider.Display} sent a reply that could not be read.", innerException: exception);
        }
    }

    internal static async Task<ModelException> RefusalAsync(
        ProviderEntry provider, HttpResponseMessage response, CancellationToken cancellationToken)
    {
        ChunkError? error = null;
        try
        {
            error = (await response.Content.ReadFromJsonAsync(Json.CompletionChunk, cancellationToken))?.Error;
        }
        // A gateway in between may answer with a page of its own, which is not read as JSON; the status still says enough.
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
        }

        var status = response.IsSuccessStatusCode && error?.Code.ValueKind == JsonValueKind.Number
            ? error.Code.GetInt32()
            : (int)response.StatusCode;
        return Failure(provider, status, error?.Message, response.Headers.RetryAfter?.Delta);
    }

    internal static ModelException Failure(ProviderEntry provider, int status, string? providerMessage, TimeSpan? retryAfter = null)
    {
        var (code, message) = status switch
        {
            401 => (
                TurnErrorCodes.ProviderAuth,
                provider.KeyName is { } keyName ? $"{provider.Display} refused the API key. Check {keyName}." : $"{provider.Display} refused the request."),
            402 => (TurnErrorCodes.InsufficientCredit, $"The {provider.Display} account or key is out of credit."),
            429 => (TurnErrorCodes.RateLimited, $"{provider.Display} is limiting the rate of requests. Try again shortly."),
            408 or >= 500 or < 400 => (
                TurnErrorCodes.ProviderError,
                provider.OpenRouterExtensions ? $"OpenRouter or the model's host failed ({status})." : $"{provider.Display} failed ({status})."),
            _ => (TurnErrorCodes.RequestRejected, $"{provider.Display} rejected the request ({status})."),
        };
        if (providerMessage?.Length > ProviderMessageLength)
        {
            providerMessage = providerMessage[..ProviderMessageLength] + "...";
        }

        return new ModelException(code, message, providerMessage)
        {
            IsTransient = status is 408 or 429 or >= 500,
            RetryAfter = retryAfter,
        };
    }

    private sealed class PendingCall
    {
        public string Id { get; set; } = "";

        public string Name { get; set; } = "";

        public StringBuilder Arguments { get; } = new();
    }
}
