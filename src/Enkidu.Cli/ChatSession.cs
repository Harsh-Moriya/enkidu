using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>
/// A chat in a new conversation. What is typed is a message, whose reply is shown as it arrives, unless it is a
/// slash command.
/// </summary>
internal sealed class ChatSession(ServiceClient service, TextReader input, TextWriter output)
{
    private static ContractsJsonContext Json => ContractsJsonContext.Default;

    /// <summary>Runs until <c>/exit</c> or the end of the input.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var conversation = await service.CreateConversationAsync(cancellationToken);
        await output.WriteLineAsync("Type a message. /help lists the commands, and /exit leaves.");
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
            if (line.StartsWith('\u001a'))
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (CommandName(line) is { } name)
            {
                if (!await RunCommandAsync(name))
                {
                    return;
                }

                continue;
            }

            await service.PostMessageAsync(conversation.Id, line, cancellationToken);
            seen = await ShowReplyAsync(conversation.Id, seen, cancellationToken);
        }
    }

    // A line such as "/etc/hosts is missing" is a message, since no command name holds a second slash. So is one
    // that starts with a space.
    private static string? CommandName(string line)
    {
        if (!line.StartsWith('/') || line.Contains('\n'))
        {
            return null;
        }

        var name = line.Split((char[]?)null, 2)[0];
        return name[1..].All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ? name : null;
    }

    private SlashCommand[] Commands() =>
    [
        new("/help", "List the commands.", ShowHelpAsync),
        new("/exit", "Leave the chat. The service keeps running.", () => Task.FromResult(false)),
    ];

    /// <returns>Whether the chat goes on.</returns>
    private async Task<bool> RunCommandAsync(string name)
    {
        if (Commands().FirstOrDefault(command => command.Name == name) is { } known)
        {
            return await known.RunAsync();
        }

        await output.WriteLineAsync($"(There is no command {name}. /help lists the commands.)");
        return true;
    }

    private async Task<bool> ShowHelpAsync()
    {
        foreach (var command in Commands())
        {
            await output.WriteLineAsync($"{command.Name}  {command.Description}");
        }

        await output.WriteLineAsync("Start a line with a space to send a message that begins with a slash.");
        return true;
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
                    // The full reply holds more than was shown when pieces were removed while the stream was down.
                    var reply = entry.Data.Deserialize(Json.MessageData)!.Content;
                    await ShowAsync(shown, reply[shown.Length..], cancellationToken);
                    break;

                case EventTypes.TurnCompleted:
                    if (shown.Length > 0)
                    {
                        await output.WriteLineAsync();
                    }

                    var ended = entry.Data.Deserialize(Json.TurnCompletedData)!;
                    if (ended.Status == TurnStatuses.Failed)
                    {
                        var reason = ended.Error?.Message ?? "The service log has the details.";
                        await output.WriteLineAsync($"(The reply failed. {TerminalText.Clean(reason)})");
                    }
                    else if (ended.Status == TurnStatuses.Interrupted)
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
        // Counted as received, so that it lines up with the finished reply.
        shown.Append(text);
        await output.WriteAsync(TerminalText.Clean(text));
        await output.FlushAsync(cancellationToken);
    }

    /// <param name="Name">What is typed, with its slash.</param>
    /// <param name="Description">What it does, as <c>/help</c> says it.</param>
    /// <param name="RunAsync">Does it, and answers whether the chat goes on.</param>
    private sealed record SlashCommand(string Name, string Description, Func<Task<bool>> RunAsync);
}
