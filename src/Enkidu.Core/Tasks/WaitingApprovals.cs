using Enkidu.Contracts;
using Enkidu.Core.Conversations;

namespace Enkidu.Core.Tasks;

/// <summary>The questions about calls that are waiting for an answer, with the task and the time limit of each.</summary>
public sealed class WaitingApprovals(ConversationStore conversations, ApprovalBroker approvals, TaskRuns runs, EventLog events)
{
    /// <summary>Every question waiting in this service, oldest first.</summary>
    public IReadOnlyList<PendingApproval> List() =>
    [
        .. conversations.PendingApprovals().Where(asked => approvals.IsWaiting(asked.ApprovalId)).Select(asked =>
            Describe(asked.ApprovalId, conversations.RootOf(asked.ConversationId, asked.TurnId), asked.Tool, asked.Summary, asked.AskedAt, approvals.CanGrant(asked.ApprovalId), approvals.ChoicesOf(asked.ApprovalId))),
    ];

    /// <summary>A question, as it is shown to the user, in the chat a person started that it belongs to.</summary>
    public PendingApproval Describe(Guid approvalId, Guid root, string tool, string summary, DateTimeOffset askedAt, bool canGrant, QuestionChoices? choices)
    {
        var task = runs.TaskOfChat(root);
        var limit = runs.WaitLimit(root);
        return new PendingApproval(
            approvalId,
            root,
            tool,
            summary,
            askedAt,
            limit is null ? null : askedAt + limit,
            task?.QualifiedName,
            PendingKinds.Of(tool),
            canGrant,
            Watched: events.Followers(root) > 0)
        {
            Choices = choices,
        };
    }
}
