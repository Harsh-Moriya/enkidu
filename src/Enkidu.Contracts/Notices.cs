namespace Enkidu.Contracts;

/// <summary>The sorts of notice that <c>GET /v1/notices</c> sends.</summary>
public static class NoticeTypes
{
    /// <summary>The stream is open and nothing sent from here on will be missed, so a client lists what it has missed so far.</summary>
    public const string Ready = "ready";

    /// <summary>A call waits for an answer. Carries <see cref="Notice.Question"/>.</summary>
    public const string ApprovalRequested = "approval.requested";

    /// <summary>A question was answered, or expired, or its turn ended. Carries <see cref="Notice.ApprovalId"/> and <see cref="Notice.Outcome"/>.</summary>
    public const string ApprovalResolved = "approval.resolved";

    /// <summary>A task's run ended. Carries <see cref="Notice.Run"/>.</summary>
    public const string RunEnded = "run.ended";

    /// <summary>The last client following a chat left while a question about it waits. Carries <see cref="Notice.ConversationId"/>.</summary>
    public const string ChatUnwatched = "chat.unwatched";

    /// <summary>A sign-in to another service no longer works. Carries <see cref="Notice.Account"/>.</summary>
    public const string SignInEnded = "account.ended";
}

/// <summary>
/// A hint that something happened anywhere in the service. Notices are not stored: a client that was away lists what it
/// missed from <c>GET /v1/approvals?pending</c> and <c>GET /v1/runs?endedAfter=</c>.
/// </summary>
/// <param name="Type">One of <see cref="NoticeTypes"/>.</param>
/// <param name="At">When it happened.</param>
/// <param name="ConversationId">The chat it is about: the one a person started, for a question.</param>
/// <param name="Question">The question that was asked.</param>
/// <param name="ApprovalId">The question that was settled.</param>
/// <param name="Outcome">One of <see cref="ApprovalStatuses"/>: how it was settled.</param>
/// <param name="Run">The run that ended.</param>
/// <param name="Kind">One of <see cref="PendingKinds"/>: what sort of question was settled.</param>
/// <param name="Account">The service whose sign-in ended: <c>Google</c>, or the host of a server.</param>
public sealed record Notice(
    string Type,
    DateTimeOffset At,
    Guid? ConversationId = null,
    PendingApproval? Question = null,
    Guid? ApprovalId = null,
    string? Outcome = null,
    TaskRunReport? Run = null,
    string? Kind = null,
    string? Account = null);

/// <summary>A run of a task, with the task's name.</summary>
/// <param name="Task">The task, <c>space:name</c> for a space's.</param>
/// <param name="Run">The run, which has ended.</param>
public sealed record TaskRunReport(string Task, TaskRunInfo Run);

/// <param name="Items">The runs that ended, oldest first.</param>
public sealed record TaskRunReportList(IReadOnlyList<TaskRunReport> Items);
