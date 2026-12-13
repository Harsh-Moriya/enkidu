using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;

namespace Enkidu.Core.Models;

/// <summary>
/// What the clients of the providers have in common: sending a request whose reply streams, waiting for its next event, and
/// asking again after a passing failure.
/// </summary>
/// <param name="http">Sends the requests; its own timeout must be off, as replies can stream for long.</param>
/// <param name="provider">The provider, which messages name.</param>
/// <param name="time">Times the waits between attempts.</param>
/// <param name="silenceLimit">How long to wait for the next event before giving a reply up.</param>
internal sealed class ProviderCall(HttpClient http, ProviderEntry provider, TimeProvider time, TimeSpan? silenceLimit)
{
    private const int Attempts = 4;

    private static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(1);

    // A provider asking for longer than this is better reported than waited for.
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(30);

    // Generous, because a model may think for minutes before its first word.
    private readonly TimeSpan _silenceLimit = silenceLimit ?? TimeSpan.FromMinutes(5);

    /// <remarks>Asks again after a passing failure, but only while nothing of the reply has been handed out.</remarks>
    public async IAsyncEnumerable<ModelOutput> ReplyAsync(
        Func<CancellationToken, IAsyncEnumerable<ModelOutput>> attempt,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var backOff = FirstWait;
        for (var number = 1; ; number++)
        {
            var handedOut = false;
            var wait = TimeSpan.Zero;
            await using var outputs = attempt(cancellationToken).GetAsyncEnumerator(cancellationToken);
            while (true)
            {
                try
                {
                    if (!await outputs.MoveNextAsync())
                    {
                        yield break;
                    }
                }
                catch (ModelException failure) when (failure.IsTransient && !handedOut && number < Attempts
                    && (failure.RetryAfter ?? backOff) <= LongestWait)
                {
                    wait = failure.RetryAfter ?? backOff;
                    break;
                }

                handedOut = true;
                yield return outputs.Current;
            }

            await Task.Delay(wait, time, cancellationToken);
            backOff *= 2;
        }
    }

    /// <returns>The response, once its headers are in and it is a stream of events. The message is disposed.</returns>
    public async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage message, CancellationTokenSource silence, CancellationToken cancellationToken)
    {
        using var sent = message;
        silence.CancelAfter(_silenceLimit);
        try
        {
            var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, silence.Token);
            // A request can also be refused with a successful status and a plain JSON body.
            if (response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType != "application/json")
            {
                return response;
            }

            using (response)
            {
                throw await OpenAiCompatibleModel.RefusalAsync(provider, response, silence.Token);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            throw Unreachable($"{provider.Display} at {message.RequestUri!.Host} could not be reached.", exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw TimedOut(exception);
        }
    }

    /// <summary>The next event's data, or null at the end of the stream.</summary>
    public async Task<string?> NextAsync(
        IAsyncEnumerator<SseItem<string>> events,
        bool replyFinished,
        CancellationTokenSource silence,
        CancellationToken cancellationToken)
    {
        silence.CancelAfter(_silenceLimit);
        try
        {
            return await events.MoveNextAsync() ? events.Current.Data : null;
        }
        // A finished reply is not lost to a connection that fails while closing.
        catch (Exception exception) when (replyFinished && !cancellationToken.IsCancellationRequested
            && exception is HttpRequestException or IOException or OperationCanceledException)
        {
            return null;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            throw Unreachable($"The connection to {provider.Display} was lost during the reply.", exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw TimedOut(exception);
        }
    }

    public static ModelException Unreachable(string message, Exception? exception) =>
        new(Enkidu.Contracts.TurnErrorCodes.ProviderUnreachable, message, innerException: exception) { IsTransient = true };

    // Not tried again: the wait has been long already, and the model may be billing for the silence.
    private ModelException TimedOut(Exception exception) => new(
        Enkidu.Contracts.TurnErrorCodes.ProviderTimeout,
        $"{provider.Display} sent nothing for {_silenceLimit.TotalSeconds:0} seconds.",
        innerException: exception);
}
