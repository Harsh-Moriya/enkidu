using Enkidu.Contracts;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Conversations;

/// <summary>The call that asks for work to be handed over.</summary>
/// <param name="ConversationId">The conversation it is made in.</param>
/// <param name="Turn">Its turn.</param>
/// <param name="Scope">Who is asking.</param>
/// <param name="CallId">The model's id for the call.</param>
public sealed record HandOffCall(Guid ConversationId, QueuedTurn Turn, TurnScope Scope, string CallId);

/// <summary>Has work done in a linked conversation, by another agent, while the call that asked for it waits.</summary>
/// <param name="paths">Where the agents and spaces are.</param>
/// <param name="conversations">Where the linked conversation is made.</param>
/// <param name="run">Answers what is queued in a conversation, and returns when nothing is.</param>
/// <param name="cancel">Ends a turn early.</param>
public sealed class HandOffs(EnkiduPaths paths, ConversationStore conversations, Func<Guid, Task> run, Func<Guid, Guid, Task> cancel)
{
    /// <summary>How many hand-offs one message of the user can lead to, so that agents cannot pass work around for ever.</summary>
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
        var asked = call.Turn.TurnId;
        for (var by = call.Turn.By; by is not null; by = by.By)
        {
            asked = by.TurnId;
        }

        if (conversations.HandOffsFrom(asked) >= MostPerMessage)
        {
            throw new ToolException($"No more than {MostPerMessage} hand-offs can be made for one message. Do the rest yourself.");
        }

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
            task);
        conversations.AnnounceHandOff(
            call.ConversationId,
            new HandOffStartedData(call.Turn.TurnId, call.CallId, conversationId, receiver.Name, receiverSpace?.Name));

        var done = run(conversationId);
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

        var (status, reply, error) = conversations.Outcome(conversationId, turnId);
        var who = receiverSpace is null ? receiver.Name : $"{receiver.Name} in the space {receiverSpace.Name}";
        return status == TurnStatuses.Completed
            ? $"{who} finished the task, in chat {conversationId}. Its reply:\n\n{reply}"
            : throw new ToolException(
                $"The work handed to {who} did not finish, in chat {conversationId}. {error ?? "It was interrupted."}");
    }
}
