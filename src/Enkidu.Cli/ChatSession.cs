using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>A line-by-line chat in a new conversation: each line is a message, and its reply is shown as it arrives.</summary>
internal sealed class ChatSession(ServiceClient service, TextReader input, TextWriter output)
{
    private static ContractsJsonContext Json => ContractsJsonContext.Default;

    /// <summary>Runs until <c>/exit</c> or the end of the input.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var conversation = await service.CreateConversationAsync(cancellationToken);
        await output.WriteLineAsync("Type a message. /exit leaves, and the service keeps running.");
        long seen = 0;
        while (true)
        {
            await output.WriteAsync("> ");
            await output.FlushAsync(cancellationToken);
            var line = await input.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                // Leaves the shell's prompt on a line of its own.
                await output.WriteLineAsync();
                return;
            }

            // A Windows console hands over Ctrl+Z as a character rather than as the end of the input.
            if (line.Trim() == "/exit" || line.StartsWith('\u001a'))
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            await service.PostMessageAsync(conversation.Id, line, cancellationToken);
            seen = await ShowReplyAsync(conversation.Id, seen, cancellationToken);
        }
    }

    /// <summary>Writes the reply of the turn that follows event <paramref name="after"/>.</summary>
    /// <returns>The number of the event that ended the turn.</returns>
    private async Task<long> ShowReplyAsync(Guid conversationId, long after, CancellationToken cancellationToken)
    {
        var shown = new StringBuilder();
        await foreach (var entry in service.FollowAsync(conversationId, after, cancellationToken))
        {
            switch (entry.Type)
            {
                case EventTypes.MessageDelta:
                    await ShowAsync(shown, entry.Data.Deserialize(Json.MessageDeltaData)!.Text, cancellationToken);
                    break;

                case EventTypes.MessageCompleted:
                    var reply = entry.Data.Deserialize(Json.MessageData)!.Content;
                    // The full reply is the authority. It holds more than was shown when pieces were removed
                    // while the stream was down, and replaces what was shown if the two disagree.
                    if (!reply.StartsWith(shown.ToString(), StringComparison.Ordinal))
                    {
                        await output.WriteLineAsync();
                        shown.Clear();
                    }

                    await ShowAsync(shown, reply[shown.Length..], cancellationToken);
                    break;

                case EventTypes.TurnCompleted:
                    if (shown.Length > 0)
                    {
                        await output.WriteLineAsync();
                    }

                    var status = entry.Data.Deserialize(Json.TurnCompletedData)!.Status;
                    if (status == TurnStatuses.Failed)
                    {
                        await output.WriteLineAsync("(The reply failed. The service log has the details.)");
                    }
                    else if (status == TurnStatuses.Interrupted)
                    {
                        await output.WriteLineAsync("(The reply was interrupted.)");
                    }

                    return entry.Seq;
            }
        }

        throw new UnreachableException("Following ends only by failing.");
    }

    private async Task ShowAsync(StringBuilder shown, string text, CancellationToken cancellationToken)
    {
        shown.Append(text);
        await output.WriteAsync(text);
        await output.FlushAsync(cancellationToken);
    }
}
