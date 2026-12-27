using Enkidu.Contracts;
using Enkidu.Core.Files;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Conversations;

/// <summary>The call that asks for work to be handed over.</summary>
/// <param name="ConversationId">The conversation it is made in.</param>
/// <param name="Turn">Its turn.</param>
/// <param name="Scope">Who is asking.</param>
/// <param name="CallId">The model's id for the call.</param>
/// <param name="Model">The model the turn is answered by.</param>
public sealed record HandOffCall(Guid ConversationId, QueuedTurn Turn, TurnScope Scope, string CallId, string Model);

/// <summary>Has work done in a linked conversation, by another agent or a sub-agent, while the call that asked for it waits.</summary>
/// <param name="paths">Where the agents and spaces are.</param>
/// <param name="conversations">Where the linked conversation is made.</param>
/// <param name="run">Answers what is queued in a conversation, and returns when the given turn has ended.</param>
/// <param name="cancel">Ends a turn early.</param>
/// <param name="told">
/// What the chat handed to is told, given the chat that hands over and the work as it was asked; null tells it the work as asked.
/// </param>
public sealed class HandOffs(
    EnkiduPaths paths, ConversationStore conversations, Func<Guid, Guid, Task> run, Func<Guid, Guid, Task> cancel,
    Func<Guid, string, string>? told = null)
{
    /// <summary>
    /// How many hand-offs and sub-agents one message of the user can lead to, so that agents cannot pass work around
    /// for ever.
    /// </summary>
    internal const int MostPerMessage = 10;

    /// <summary>Hands the task over and waits for the reply, which it returns.</summary>
    /// <param name="call">Who asks.</param>
    /// <param name="agent">The agent named; null for a space's lead.</param>
    /// <param name="space">The space named; null for work that stays where it is.</param>
    /// <param name="task">What is to be done.</param>
    /// <param name="cancellationToken">Ends the handed work too.</param>
    /// <exception cref="ToolException">The work cannot be handed there, or it did not finish.</exception>
    public async Task<string> RunAsync(HandOffCall call, string? agent, string? space, string task, CancellationToken cancellationToken)
    {
        var (receiver, receiverSpace) = HandOffTargets.Resolve(paths, call.Scope, agent, space);
        RefuseTooMany(call);
        if (receiverSpace?.WorkingFolder is { } own && !Directory.Exists(own))
        {
            throw new ToolException($"The working folder of the space {receiverSpace.Name}, {own}, is not a folder on this computer.");
        }

        var (conversationId, turnId) = conversations.HandOver(
            call.ConversationId,
            call.Turn.TurnId,
            call.CallId,
            receiverSpace?.Id,
            receiverSpace?.WorkingFolder ?? call.Turn.WorkingDirectory,
            receiver.IsOrchestrator ? null : receiver.Id,
            // Named by its task, so that no model need be asked for a title.
            ConversationTitles.Clean(task),
            told?.Invoke(call.ConversationId, task) ?? task);
        conversations.AnnounceHandOff(
            call.ConversationId,
            new HandOffStartedData(call.Turn.TurnId, call.CallId, conversationId, receiver.Name, receiverSpace?.Name));

        var (status, reply, error) = await UntilDoneAsync(conversationId, turnId, cancellationToken);
        var who = receiverSpace is null ? receiver.Name : $"{receiver.Name} in the space {receiverSpace.Name}";
        var sent = SentBy(conversationId, turnId);
        return status == TurnStatuses.Completed
            ? $"{who} finished the task, in chat {conversationId}. Its reply:\n\n{reply}{sent}"
            : throw new ToolException(
                $"The work handed to {who} did not finish, in chat {conversationId}. {error ?? "It was interrupted."}{sent}");
    }

    /// <summary>Has one job done by a sub-agent and waits for its reply, which it returns.</summary>
    /// <param name="call">Who asks.</param>
    /// <param name="task">The job.</param>
    /// <param name="cancellationToken">Ends the sub-agent too.</param>
    /// <exception cref="ToolException">Too many have been started, or the job did not finish.</exception>
    public async Task<string> SpawnAsync(HandOffCall call, string task, CancellationToken cancellationToken)
    {
        RefuseTooMany(call);
        // The same agent, in the same space and folder, on the same model: only the conversation is new.
        var (conversationId, turnId) = conversations.HandOver(
            call.ConversationId,
            call.Turn.TurnId,
            call.CallId,
            call.Turn.SpaceId,
            call.Turn.WorkingDirectory,
            call.Turn.AgentId,
            ConversationTitles.Clean(task),
            task,
            ConversationKinds.SubAgent,
            call.Model,
            call.Turn.Reasoning);
        conversations.AnnounceHandOff(
            call.ConversationId,
            new HandOffStartedData(
                call.Turn.TurnId, call.CallId, conversationId, call.Scope.Agent.Name, call.Scope.Space?.Name, ConversationKinds.SubAgent));

        var (status, reply, error) = await UntilDoneAsync(conversationId, turnId, cancellationToken);
        var sent = SentBy(conversationId, turnId);
        return status == TurnStatuses.Completed
            ? $"The sub-agent finished, in chat {conversationId}. Its reply:\n\n{reply}{sent}"
            : throw new ToolException($"The sub-agent did not finish, in chat {conversationId}. {error ?? "It was interrupted."}{sent}");
    }

    // The files the work sent to the user, named again for the chat that asked, which is the one the user sees. Only the
    // results of tools that send are read, since another's could hold such a line from a file or a page.
    private string SentBy(Guid conversationId, Guid turnId)
    {
        var history = conversations.History(conversationId, turnId);
        var sends = history.SelectMany(message => message.ToolCalls)
            .Where(call => call.Name is SendFileTool.Name or DelegateTool.Name or SpawnTool.Name)
            .Select(call => call.Id)
            .ToHashSet();
        var lines = history
            .Where(message => message.ToolCallId is { } call && sends.Contains(call))
            .SelectMany(message => SentFiles.Lines().Matches(message.Content).Select(match => match.Value))
            .ToList();
        return lines.Count == 0 ? "" : $"\n\nFiles sent to the user:\n{string.Join('\n', lines)}";
    }

    private void RefuseTooMany(HandOffCall call)
    {
        var asked = call.Turn.TurnId;
        for (var by = call.Turn.By; by is not null; by = by.By)
        {
            asked = by.TurnId;
        }

        if (conversations.HandOffsFrom(asked) >= MostPerMessage)
        {
            throw new ToolException(
                $"No more than {MostPerMessage} hand-offs and sub-agents can be made for one message. Do the rest yourself.");
        }
    }

    private async Task<(string Status, string? Reply, string? Error)> UntilDoneAsync(
        Guid conversationId, Guid turnId, CancellationToken cancellationToken)
    {
        var done = run(conversationId, turnId);
        try
        {
            await done.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // The caller's turn is over, so the work done for it is too, and has ended by the time the caller's has.
            await cancel(conversationId, turnId);
            await done;
            throw;
        }

        return conversations.Outcome(conversationId, turnId);
    }
}
