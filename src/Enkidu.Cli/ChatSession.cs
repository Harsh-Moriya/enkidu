using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>
/// A chat, in a new conversation or one that is resumed. What is typed is a message, whose reply is shown as it
/// arrives, unless it is a slash command.
/// </summary>
/// <param name="resume">The conversation to carry on; null starts a new one.</param>
internal sealed class ChatSession(
    ServiceClient service, string workingDirectory, ReadEntry read, ReadAnswer answer, ChatScreen screen, Guid? resume = null)
{
    private const int ShownArguments = 100;

    private const int RecentChats = 10;

    private static readonly TimeSpan BeforeAskingAgain = TimeSpan.FromSeconds(1);

    private Guid _conversationId;

    // The number of the last event shown, which the next reply is followed from.
    private long _seen;

    private static ContractsJsonContext Json => ContractsJsonContext.Default;

    /// <summary>Runs until <c>/exit</c> or the end of the input.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await screen.HintAsync("Type a message. /help lists the commands, and /exit leaves.");
        if (resume is { } earlier)
        {
            await OpenAsync(earlier, cancellationToken);
        }
        else
        {
            _conversationId = (await service.CreateConversationAsync(workingDirectory, cancellationToken)).Id;
        }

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
                if (!await RunCommandAsync(name, line[name.Length..].Trim(), cancellationToken))
                {
                    return;
                }

                continue;
            }

            var posted = await service.PostMessageAsync(_conversationId, line, cancellationToken);
            _seen = await AwaitReplyAsync(posted.TurnId, entry.Interrupted);
        }

        // Shows the reply, and has the service stop writing it if the user interrupts.
        async Task<long> AwaitReplyAsync(Guid turnId, CancellationToken interrupted)
        {
            var showing = ShowReplyAsync(_conversationId, _seen, cancellationToken);
            try
            {
                return await showing.WaitAsync(interrupted);
            }
            catch (OperationCanceledException) when (interrupted.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                await service.CancelTurnAsync(_conversationId, turnId, cancellationToken);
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
        new("/help", "List the commands.", (_, _) => ShowHelpAsync()),
        new("/resume", "List recent chats, or carry on with one: /resume <id>.", ResumeAsync),
        new("/exit", "Leave the chat. The service keeps running.", (_, _) => Task.FromResult(false)),
    ];

    /// <returns>Whether the chat goes on.</returns>
    private async Task<bool> RunCommandAsync(string name, string arguments, CancellationToken cancellationToken)
    {
        if (Commands().FirstOrDefault(command => command.Name == name) is { } known)
        {
            return await known.RunAsync(arguments, cancellationToken);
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

    private async Task<bool> ResumeAsync(string which, CancellationToken cancellationToken)
    {
        if (which.Length == 0)
        {
            var recent = await service.ListConversationsAsync(ArchiveFilters.Exclude, query: null, RecentChats, cancellationToken);
            if (recent.Count == 0)
            {
                await screen.NoticeAsync("(There are no earlier chats.)");
                return true;
            }

            foreach (var line in ChatListing.Lines(recent))
            {
                await screen.LineAsync(line);
            }

            await screen.HintAsync("/resume <id> carries on with one of them.");
            return true;
        }

        try
        {
            await OpenAsync(await ChatListing.FindAsync(service, which, cancellationToken), cancellationToken);
        }
        catch (ServiceException problem)
        {
            await screen.NoticeAsync($"({problem.Message})");
        }

        return true;
    }

    // Shows what was said, and the reply still being written if there is one, and carries on in that conversation.
    private async Task OpenAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        var chat = await service.GetConversationAsync(conversationId, cancellationToken);
        await screen.HintAsync($"Resuming: {chat.Summary.Title ?? chat.Summary.Preview ?? "an empty chat"}");
        if (chat.Summary.WorkingDirectory is { } folder && !string.Equals(folder, workingDirectory, StringComparison.OrdinalIgnoreCase))
        {
            await screen.HintAsync($"(Its tools work in {folder}, not here.)");
        }

        // The turn still being answered is shown as it is replayed, with what it asked and was asked.
        var replayed = chat.Active?.TurnId;
        foreach (var message in chat.Messages.Where(message => message.TurnId != replayed || message.Role == MessageRoles.User))
        {
            await ShowStoredAsync(message, cancellationToken);
        }

        _conversationId = conversationId;
        _seen = chat.LastEventSeq;
        if (chat.Active is { } active)
        {
            _seen = await ShowReplyAsync(conversationId, active.FollowAfter, cancellationToken);
        }
    }

    private async Task ShowStoredAsync(StoredMessage message, CancellationToken cancellationToken)
    {
        switch (message.Role)
        {
            case MessageRoles.User:
                await screen.WriteAsync("> ", cancellationToken);
                await screen.LineAsync(message.Content);
                break;

            case MessageRoles.Assistant:
                if (message.Content.Length > 0)
                {
                    await screen.LineAsync(message.Content.TrimEnd('\n'));
                }

                foreach (var call in message.ToolCalls ?? [])
                {
                    await screen.HintAsync($"({call.Name} {OnOneLine(call.Arguments)})");
                }

                break;

            default:
                if (message.Failed)
                {
                    await screen.NoticeAsync($"({message.Tool} failed: {OnOneLine(message.Content)})");
                }

                break;
        }
    }

    /// <summary>
    /// Writes the replies and tool calls of the turn that follows event <paramref name="after"/>, and puts its
    /// requests for approval to the user.
    /// </summary>
    /// <returns>The number of the event that ended the turn.</returns>
    private async Task<long> ShowReplyAsync(Guid conversationId, long after, CancellationToken cancellationToken)
    {
        // What has been shown of the message being written. A turn that calls tools has several.
        var shown = new StringBuilder();
        // A question is asked beside the following, since it can be settled while the user thinks about it.
        CancellationTokenSource? settled = null;
        var asking = Task.FromResult(false);
        try
        {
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

                    case EventTypes.ApprovalRequested:
                        var request = entry.Data.Deserialize(Json.ApprovalRequestedData)!;
                        settled = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        asking = AskAsync(conversationId, request, settled.Token, cancellationToken);
                        break;

                    case EventTypes.ApprovalResolved:
                        var resolved = entry.Data.Deserialize(Json.ApprovalResolvedData)!;
                        if (!await WithdrawAsync())
                        {
                            // The question's line is still open.
                            await screen.LineAsync();
                            if (resolved.Status != ApprovalStatuses.Expired)
                            {
                                var how = resolved.Status == ApprovalStatuses.Approved ? "Allowed" : "Declined";
                                await screen.NoticeAsync($"({how} from elsewhere.)");
                            }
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
        }
        finally
        {
            await WithdrawAsync();
        }

        throw new UnreachableException("Following ends only by failing.");

        // Stops asking, and says whether the user's own answer was the one taken.
        async Task<bool> WithdrawAsync()
        {
            if (settled is null)
            {
                return false;
            }

            await settled.CancelAsync();
            try
            {
                return await asking;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            finally
            {
                settled.Dispose();
                settled = null;
            }
        }
    }

    // A diff or a command takes several lines, each shown as it is with only what could hide the rest made visible.
    private async Task ShowRequestAsync(ApprovalRequestedData request)
    {
        var lines = request.Summary.Split('\n');
        if (lines.Length == 1)
        {
            await screen.NoticeAsync($"({request.Tool} asks for your approval: {TerminalText.Reveal(request.Summary)})");
            return;
        }

        await screen.NoticeAsync($"({request.Tool} asks for your approval:)");
        foreach (var line in lines)
        {
            await screen.LineAsync($"  {TerminalText.Reveal(line.Replace("\t", "    "))}");
        }
    }

    /// <returns>Whether the user's answer was taken.</returns>
    private async Task<bool> AskAsync(
        Guid conversationId, ApprovalRequestedData request, CancellationToken settled, CancellationToken cancellationToken)
    {
        await ShowRequestAsync(request);
        await screen.HintAsync($"y = yes, n = no, a = yes, and do not ask about {request.Tool} again in this chat");
        while (true)
        {
            var typed = await answer(settled);
            if (typed is null)
            {
                await screen.LineAsync();
                await screen.NoticeAsync("(There is no more input, so the call is declined.)");
            }

            var decision = typed is null ? ApprovalAnswers.No : typed.Trim().ToLowerInvariant() switch
            {
                "y" or "yes" => ApprovalAnswers.Yes,
                "n" or "no" => ApprovalAnswers.No,
                "a" or "always" => ApprovalAnswers.YesForChat,
                _ => null,
            };
            if (decision is null)
            {
                continue;
            }

            try
            {
                // Once given, an answer is sent even if the question is being settled just then.
                return await service.AnswerApprovalAsync(conversationId, request.ApprovalId, decision, cancellationToken);
            }
            catch (Exception problem) when (problem is ServiceException or HttpRequestException)
            {
                await screen.NoticeAsync($"(The answer could not be sent. {problem.Message})");
                await Task.Delay(BeforeAskingAgain, settled);
            }
        }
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
    /// <param name="RunAsync">Does it, given what was typed after the name, and answers whether the chat goes on.</param>
    private sealed record SlashCommand(string Name, string Description, Func<string, CancellationToken, Task<bool>> RunAsync);
}
