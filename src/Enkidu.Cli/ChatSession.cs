using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>
/// A chat in a new conversation. What is typed is a message, whose reply is shown as it arrives, unless it is a
/// slash command.
/// </summary>
internal sealed class ChatSession(ServiceClient service, string workingDirectory, ReadEntry read, ChatScreen screen)
{
    private const int ShownArguments = 100;

    private static ContractsJsonContext Json => ContractsJsonContext.Default;

    /// <summary>Runs until <c>/exit</c> or the end of the input.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var conversation = await service.CreateConversationAsync(workingDirectory, cancellationToken);
        await screen.HintAsync("Type a message. /help lists the commands, and /exit leaves.");
        long seen = 0;
        while (true)
        {
            if (await read(cancellationToken) is not { } entry)
            {
                return;
            }

            var line = entry.Text;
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

            var posted = await service.PostMessageAsync(conversation.Id, line, cancellationToken);
            seen = await AwaitReplyAsync(posted.TurnId, entry.Interrupted);
        }

        // Shows the reply, and has the service stop writing it if the user interrupts.
        async Task<long> AwaitReplyAsync(Guid turnId, CancellationToken interrupted)
        {
            var showing = ShowReplyAsync(conversation.Id, seen, cancellationToken);
            try
            {
                return await showing.WaitAsync(interrupted);
            }
            catch (OperationCanceledException) when (interrupted.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                await service.CancelTurnAsync(conversation.Id, turnId, cancellationToken);
                // The turn's end is shown like any other.
                return await showing;
            }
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

        await screen.NoticeAsync($"(There is no command {name}. /help lists the commands.)");
        return true;
    }

    private async Task<bool> ShowHelpAsync()
    {
        foreach (var command in Commands())
        {
            await screen.LineAsync($"{command.Name}  {command.Description}");
        }

        await screen.HintAsync("At a terminal, Shift+Enter starts a new line and the up arrow recalls earlier messages.");
        await screen.HintAsync("There, Ctrl+C or Esc cancels a reply as it arrives.");
        await screen.HintAsync("Start a line with a space to send a message that begins with a slash.");
        return true;
    }

    /// <summary>Writes the replies and tool calls of the turn that follows event <paramref name="after"/>.</summary>
    /// <returns>The number of the event that ended the turn.</returns>
    private async Task<long> ShowReplyAsync(Guid conversationId, long after, CancellationToken cancellationToken)
    {
        // What has been shown of the message being written. A turn that calls tools has several.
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
                    await EndLineAsync(shown);
                    break;

                case EventTypes.ToolStarted:
                    var call = entry.Data.Deserialize(Json.ToolStartedData)!;
                    await screen.HintAsync($"({call.Name} {OnOneLine(call.Arguments)})");
                    break;

                case EventTypes.ToolCompleted:
                    var result = entry.Data.Deserialize(Json.ToolCompletedData)!;
                    if (result.Failed)
                    {
                        await screen.NoticeAsync($"({result.Name} failed: {OnOneLine(result.Content)})");
                    }

                    break;

                case EventTypes.TurnCompleted:
                    await EndLineAsync(shown);
                    var ended = entry.Data.Deserialize(Json.TurnCompletedData)!;
                    if (ended.Status == TurnStatuses.Failed)
                    {
                        var reason = ended.Error?.Message ?? "The service log has the details.";
                        await screen.FailureAsync($"(The reply failed. {reason})");
                    }
                    else if (ended.Status == TurnStatuses.Interrupted)
                    {
                        await screen.NoticeAsync("(The reply was interrupted.)");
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
        await screen.WriteAsync(text, cancellationToken);
    }

    private async Task EndLineAsync(StringBuilder shown)
    {
        // Models often end what they say before a call with a line break of their own.
        if (shown.Length > 0 && shown[^1] != '\n')
        {
            await screen.LineAsync();
        }

        shown.Clear();
    }

    private static string OnOneLine(string text)
    {
        var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= ShownArguments ? line : line[..ShownArguments] + "...";
    }

    /// <param name="Name">What is typed, with its slash.</param>
    /// <param name="Description">What it does, as <c>/help</c> says it.</param>
    /// <param name="RunAsync">Does it, and answers whether the chat goes on.</param>
    private sealed record SlashCommand(string Name, string Description, Func<Task<bool>> RunAsync);
}
