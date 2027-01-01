using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using Enkidu.Contracts;
using Enkidu.Core.Conversations;

namespace Enkidu.Core.Tasks;

/// <summary>
/// Turns what happens in the service into notices and hands them to whoever follows them. Nothing is stored: a notice is a
/// hint that a client acts on at once, and a client that missed some lists what is still open.
/// </summary>
/// <remarks>The work is done on a thread of its own, as the event log is locked when it reports an event.</remarks>
public sealed class NoticeFeed : IAsyncDisposable
{
    private readonly ConversationStore _conversations;
    private readonly EventLog _events;
    private readonly WaitingApprovals _waiting;
    private readonly TaskRuns _runs;
    private readonly TimeProvider _time;
    private readonly Action<Exception> _failed;
    private readonly Channel<Func<Notice?>> _work = Channel.CreateUnbounded<Func<Notice?>>();
    private readonly Lock _gate = new();
    private readonly List<Channel<Notice>> _followers = [];
    private readonly Task _pump;
    private bool _closed;

    /// <param name="failed">Told of a notice that could not be made, which is then not sent.</param>
    public NoticeFeed(
        ConversationStore conversations,
        EventLog events,
        WaitingApprovals waiting,
        TaskRuns runs,
        TimeProvider time,
        Action<Exception> failed)
    {
        _conversations = conversations;
        _events = events;
        _waiting = waiting;
        _runs = runs;
        _time = time;
        _failed = failed;
        events.Appended += OnAppended;
        events.Unwatched += OnUnwatched;
        _pump = Task.Run(PumpAsync);
    }

    /// <summary>
    /// Yields notices from now on until the caller stops reading or the service closes. The first is a <see cref="NoticeTypes.Ready"/>
    /// one, sent once listening has begun, so that what happened before it can be listed without a gap.
    /// </summary>
    public async IAsyncEnumerable<Notice> FollowAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var follower = Channel.CreateUnbounded<Notice>();
        lock (_gate)
        {
            if (_closed)
            {
                follower.Writer.Complete();
            }
            else
            {
                _followers.Add(follower);
            }
        }

        try
        {
            yield return new Notice(NoticeTypes.Ready, _time.GetUtcNow());
            await foreach (var notice in follower.Reader.ReadAllAsync(cancellationToken))
            {
                yield return notice;
            }
        }
        finally
        {
            lock (_gate)
            {
                _followers.Remove(follower);
            }
        }
    }

    /// <summary>Tells the feed that a run ended.</summary>
    public void RunEnded(Guid runId) => _work.Writer.TryWrite(() => _runs.Report(runId) is { } report
        ? new Notice(NoticeTypes.RunEnded, report.Run.EndedAt ?? _time.GetUtcNow(), report.Run.ConversationId, Run: report)
        : null);

    /// <summary>Tells the feed that a sign-in to another service no longer works.</summary>
    public void SignInEnded(string account) =>
        _work.Writer.TryWrite(() => new Notice(NoticeTypes.SignInEnded, _time.GetUtcNow(), Account: account));

    /// <summary>Ends every follower once it has what was already sent.</summary>
    public async ValueTask DisposeAsync()
    {
        _events.Appended -= OnAppended;
        _events.Unwatched -= OnUnwatched;
        _work.Writer.TryComplete();
        await _pump;
        lock (_gate)
        {
            _closed = true;
            foreach (var follower in _followers)
            {
                follower.Writer.TryComplete();
            }
        }
    }

    private void OnAppended(ConversationEvent appended)
    {
        if (appended.Type is EventTypes.ApprovalRequested or EventTypes.ApprovalResolved)
        {
            _work.Writer.TryWrite(() => FromEvent(appended));
        }
    }

    private void OnUnwatched(Guid conversationId) => _work.Writer.TryWrite(() =>
        _waiting.List().Any(question => question.ConversationId == conversationId)
            ? new Notice(NoticeTypes.ChatUnwatched, _time.GetUtcNow(), conversationId)
            : null);

    // A question is raised in the chat that asked and again in the one a person started, and only the second is told of.
    private Notice? FromEvent(ConversationEvent appended)
    {
        if (appended.Type == EventTypes.ApprovalRequested)
        {
            var asked = appended.Data.Deserialize(ContractsJsonContext.Default.ApprovalRequestedData)!;
            return _conversations.RootOf(appended.ConversationId, asked.TurnId) != appended.ConversationId
                ? null
                : new Notice(
                    NoticeTypes.ApprovalRequested,
                    appended.CreatedAt,
                    appended.ConversationId,
                    _waiting.Describe(asked.ApprovalId, appended.ConversationId, asked.Tool, asked.Summary, appended.CreatedAt, asked.CanGrant, asked.Choices));
        }

        var settled = appended.Data.Deserialize(ContractsJsonContext.Default.ApprovalResolvedData)!;
        return _conversations.RootOf(appended.ConversationId, settled.TurnId) != appended.ConversationId
            ? null
            : new Notice(NoticeTypes.ApprovalResolved, appended.CreatedAt, appended.ConversationId, ApprovalId: settled.ApprovalId, Outcome: settled.Status, Kind: settled.Kind);
    }

    private async Task PumpAsync()
    {
        await foreach (var make in _work.Reader.ReadAllAsync())
        {
            try
            {
                if (make() is { } notice)
                {
                    lock (_gate)
                    {
                        foreach (var follower in _followers)
                        {
                            follower.Writer.TryWrite(notice);
                        }
                    }
                }
            }
            catch (Exception exception)
            {
                _failed(exception);
            }
        }
    }
}
