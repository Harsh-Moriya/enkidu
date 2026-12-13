using Enkidu.Contracts;
using Enkidu.Core.Conversations;

namespace Enkidu.Core.Tasks;

/// <summary>The questions about calls that are waiting for an answer, with the task and the time limit of each.</summary>
public sealed class WaitingApprovals(ConversationStore conversations, ApprovalBroker approvals, TaskRuns runs)
{
    /// <summary>Every question waiting in this service, oldest first.</summary>
    public IReadOnlyList<PendingApproval> List() =>
    [
        .. conversations.PendingApprovals().Where(asked => approvals.IsWaiting(asked.ApprovalId)).Select(asked =>
        {
            var root = conversations.RootOf(asked.ConversationId, asked.TurnId);
            var task = runs.TaskOfChat(root);
            var limit = runs.WaitLimit(root);
            return new PendingApproval(
                asked.ApprovalId, root, asked.Tool, asked.Summary, asked.AskedAt, limit is null ? null : asked.AskedAt + limit, task?.QualifiedName, PendingKinds.Approval);
        }),
    ];
}
