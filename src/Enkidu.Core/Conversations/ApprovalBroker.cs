using System.Collections.Concurrent;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Conversations;

public enum ApprovalOutcome
{
    /// <summary>The answer was taken.</summary>
    Recorded,

    /// <summary>Someone answered first, or the turn ended.</summary>
    AlreadyResolved,

    /// <summary>The conversation has no such approval.</summary>
    Unknown,
}

/// <summary>Decides whether a tool call may go ahead, asking the user and waiting when their policy says to.</summary>
/// <param name="conversations">Where the questions and answers are stored.</param>
/// <param name="policy">What the user's policy says about a tool for a turn's agent and space, as it stands now.</param>
public sealed class ApprovalBroker(ConversationStore conversations, Func<string, TurnScope, Ruling> policy)
{
    private readonly ConcurrentDictionary<Guid, (TaskCompletionSource<bool> Answer, bool CanGrant)> _waiting = new();

    /// <summary>Waits as long as it takes for an answer, if one is needed.</summary>
    /// <returns>Null when the call may go ahead, otherwise why not, written for the model.</returns>
    /// <exception cref="ModelException">The policy cannot be read, so the turn cannot go on.</exception>
    public async Task<string?> PermitAsync(
        Guid conversationId, Guid turnId, TurnScope scope, ToolCall call, ToolIntent intent, CancellationToken cancellationToken)
    {
        var (rule, file) = Rule(call.Name, scope);
        if (rule == ToolRule.Deny)
        {
            return $"The user's policy does not allow {call.Name} ({file}).";
        }

        if ((rule == ToolRule.Allow && !intent.MustAsk)
            || (!intent.AskEvenIfGranted && conversations.HasGrant(conversationId, call.Name)))
        {
            return null;
        }

        var approvalId = Guid.CreateVersion7();
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Listed before anyone can hear of it, so that even the quickest answer finds it.
        _waiting[approvalId] = (answer, !intent.AskEvenIfGranted);
        try
        {
            // Work handed over says who is asking, as the question is read in another agent's chat.
            conversations.RequestApproval(
                conversationId,
                new ApprovalRequestedData(
                    approvalId, turnId, call.Id, call.Name, intent.Summary, scope.Caller is null ? null : scope.Agent.QualifiedName)
                {
                    CanGrant = !intent.AskEvenIfGranted,
                });
            return await answer.Task.WaitAsync(cancellationToken) ? null : "The user declined this call.";
        }
        finally
        {
            _waiting.TryRemove(approvalId, out _);
        }
    }

    /// <summary>Takes the user's answer, if it is the first, and lets the waiting turn go on.</summary>
    /// <param name="conversationId">The conversation that asked.</param>
    /// <param name="approvalId">What was asked.</param>
    /// <param name="answer">One of <see cref="ApprovalAnswers"/>.</param>
    public ApprovalOutcome Answer(Guid conversationId, Guid approvalId, string answer)
    {
        // A grant would allow the tool's other calls for the rest of the chat, which a question asked every time never offers.
        var known = _waiting.TryGetValue(approvalId, out var waiting);
        if (known && !waiting.CanGrant && answer == ApprovalAnswers.YesForChat)
        {
            answer = ApprovalAnswers.Yes;
        }

        var outcome = conversations.AnswerApproval(conversationId, approvalId, answer);
        if (outcome == ApprovalOutcome.Recorded && known)
        {
            waiting.Answer.TrySetResult(answer != ApprovalAnswers.No);
        }

        return outcome;
    }

    private Ruling Rule(string tool, TurnScope scope)
    {
        try
        {
            return policy(tool, scope);
        }
        catch (InvalidDataException problem)
        {
            throw new ModelException(TurnErrorCodes.InvalidPolicy, problem.Message);
        }
    }
}
