using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tests;

public sealed class TurnRunnerTests : IAsyncLifetime
{
    private const string DefaultModel = "test:default";

    private readonly TemporaryStore _store = new();
    private readonly ScriptedModel _model = new();
    private readonly ConcurrentQueue<TurnReport> _reports = new();
    private readonly List<TurnRunner> _runners = [];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private ConversationStore Conversations => _store.Conversations;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var runner in _runners)
        {
            await runner.StopAsync();
        }

        _store.Dispose();
    }

    [Fact]
    public async Task Turns_in_one_conversation_run_one_at_a_time_in_the_order_posted()
    {
        var runner = Runner(_model);
        var id = Conversations.Create(spaceId: null).Id;
        var first = Conversations.PostMessage(id, "one")!.TurnId;
        var second = Conversations.PostMessage(id, "two")!.TurnId;
        // The second answer is ready first, so running the turns side by side would finish it first.
        _model.Answer("two", "second reply");

        runner.Wake(id);
        await _store.UntilAsync(id, e => e.Type == EventTypes.TurnStarted);
        // A second wake-up, while the worker is busy, must not set a second one going.
        runner.Wake(id);
        _model.Answer("one", "first reply");

        var events = await _store.UntilEndOfAsync(id, second);
        Assert.Equal(
            [(EventTypes.TurnStarted, first), (EventTypes.TurnCompleted, first), (EventTypes.TurnStarted, second), (EventTypes.TurnCompleted, second)],
            events
                .Where(e => e.Type is EventTypes.TurnStarted or EventTypes.TurnCompleted)
                .Select(e => (e.Type, TemporaryStore.Data<TurnData>(e).TurnId)));
        Assert.Equal(
            ["first reply", "second reply"],
            events.Where(e => e.Type == EventTypes.MessageCompleted).Select(e => TemporaryStore.Data<MessageData>(e).Content));
    }

    [Fact]
    public async Task A_conversation_waiting_for_its_model_does_not_hold_up_another()
    {
        var runner = Runner(_model);
        var slow = Conversations.Create(spaceId: null).Id;
        var quick = Conversations.Create(spaceId: null).Id;
        Conversations.PostMessage(slow, "slow");
        runner.Wake(slow);
        await _store.UntilAsync(slow, e => e.Type == EventTypes.TurnStarted);

        var turn = Conversations.PostMessage(quick, "quick")!.TurnId;
        _model.Answer("quick", "done");
        runner.Wake(quick);

        await _store.UntilEndOfAsync(quick, turn);
    }

    [Fact]
    public async Task A_model_failure_fails_that_turn_and_the_next_one_still_runs()
    {
        var runner = Runner(_model);
        var id = Conversations.Create(spaceId: null).Id;
        var failing = Conversations.PostMessage(id, "one")!.TurnId;
        var next = Conversations.PostMessage(id, "two")!.TurnId;
        _model.ReplyTo("one").Complete(new TimeoutException("model gave up"));
        _model.Answer("two", "fine");

        runner.Wake(id);

        var events = await _store.UntilEndOfAsync(id, next);
        Assert.Equal(
            [
                new TurnCompletedData(failing, TurnStatuses.Failed, Internal),
                new TurnCompletedData(next, TurnStatuses.Completed),
            ],
            events.Where(e => e.Type == EventTypes.TurnCompleted).Select(TemporaryStore.Data<TurnCompletedData>));
        await runner.StopAsync();
        Assert.IsType<TimeoutException>(Assert.Single(_reports, r => r.TurnId == failing).Error);
    }

    [Fact]
    public async Task A_queue_that_cannot_be_read_is_reported_and_retried_until_it_can_be()
    {
        var reported = new TaskCompletionSource<TurnReport>();
        var runner = new TurnRunner(Conversations, _store.Agent(_model), () => DefaultModel, report => reported.TrySetResult(report));
        _runners.Add(runner);
        var id = Conversations.Create(spaceId: null).Id;
        var turn = Conversations.PostMessage(id, "one")!.TurnId;
        _model.Answer("one", "reply");
        Execute("ALTER TABLE conversations RENAME TO unavailable");

        runner.Wake(id);
        var report = await reported.Task.WaitAsync(TimeSpan.FromSeconds(10), Cancellation);
        // Nothing wakes the conversation again: whoever posted is waiting for this turn.
        Execute("ALTER TABLE unavailable RENAME TO conversations");

        Assert.Null(report.TurnId);
        Assert.NotNull(report.Error);
        Assert.NotNull(report.RetryIn);
        await _store.UntilEndOfAsync(id, turn);
    }

    [Fact]
    public async Task A_turn_that_cannot_start_ends_as_failed()
    {
        var runner = Runner(_model);
        var id = Conversations.Create(spaceId: null).Id;
        var turn = Conversations.PostMessage(id, "one")!.TurnId;
        Execute("CREATE TRIGGER refuse BEFORE UPDATE ON turns WHEN NEW.status = 'running' BEGIN SELECT RAISE(ABORT, 'refused'); END");

        runner.Wake(id);

        var events = await _store.UntilEndOfAsync(id, turn);
        Assert.Equal(new TurnCompletedData(turn, TurnStatuses.Failed, Internal), TemporaryStore.Data<TurnCompletedData>(events[^1]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_end_that_cannot_be_recorded_is_retried_without_holding_up_a_stop(bool stop)
    {
        var retrying = new TaskCompletionSource();
        var runner = new TurnRunner(Conversations, _store.Agent(_model), () => DefaultModel, report =>
        {
            _reports.Enqueue(report);
            if (report.RetryIn is not null)
            {
                retrying.TrySetResult();
            }
        });
        _runners.Add(runner);
        var id = Conversations.Create(spaceId: null).Id;
        var turn = Conversations.PostMessage(id, "one")!.TurnId;
        Execute("CREATE TRIGGER refuse BEFORE UPDATE ON turns BEGIN SELECT RAISE(ABORT, 'refused'); END");

        runner.Wake(id);
        await retrying.Task.WaitAsync(TimeSpan.FromSeconds(10), Cancellation);

        if (stop)
        {
            await runner.StopAsync().WaitAsync(TimeSpan.FromSeconds(10), Cancellation);
            Assert.Equal(turn, Conversations.NextQueuedTurn(id)!.TurnId);
            // Being stopped in the middle of a wait is not another fault.
            Assert.DoesNotContain(_reports, r => r.Error is OperationCanceledException);
        }
        else
        {
            Execute("DROP TRIGGER refuse");
            var events = await _store.UntilEndOfAsync(id, turn);
            Assert.Equal(new TurnCompletedData(turn, TurnStatuses.Failed, Internal), TemporaryStore.Data<TurnCompletedData>(events[^1]));
        }
    }

    [Fact]
    public async Task Writes_that_keep_failing_are_retried_less_and_less_often()
    {
        var waits = Channel.CreateUnbounded<TimeSpan>();
        var runner = new TurnRunner(Conversations, _store.Agent(_model), () => DefaultModel, report =>
        {
            if (report.RetryIn is { } wait)
            {
                waits.Writer.TryWrite(wait);
            }
        });
        _runners.Add(runner);
        var id = Conversations.Create(spaceId: null).Id;
        Conversations.PostMessage(id, "one");
        Execute("CREATE TRIGGER refuse BEFORE UPDATE ON turns BEGIN SELECT RAISE(ABORT, 'refused'); END");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));

        runner.Wake(id);
        var first = await waits.Reader.ReadAsync(deadline.Token);
        var since = Stopwatch.StartNew();
        var second = await waits.Reader.ReadAsync(deadline.Token);

        Assert.Equal((TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)), (first, second));
        Assert.True(since.Elapsed > TimeSpan.FromSeconds(0.8), $"Retried after only {since.Elapsed}.");
    }

    [Fact]
    public async Task A_stop_goes_through_when_the_interrupted_turn_cannot_be_recorded()
    {
        var runner = Runner(_model);
        var id = Conversations.Create(spaceId: null).Id;
        Conversations.PostMessage(id, "one");
        runner.Wake(id);
        await _store.UntilAsync(id, e => e.Type == EventTypes.TurnStarted);
        Execute("CREATE TRIGGER refuse BEFORE UPDATE ON turns BEGIN SELECT RAISE(ABORT, 'refused'); END");

        await runner.StopAsync().WaitAsync(TimeSpan.FromSeconds(10), Cancellation);

        // Tried once and left to the next start, which interrupts what it finds running.
        var last = _reports.Last();
        Assert.NotNull(last.Error);
        Assert.Null(last.RetryIn);
    }

    [Fact]
    public async Task A_worker_leaves_once_its_conversation_is_answered_and_a_later_message_gets_another()
    {
        var runner = Runner(_model);
        var id = Conversations.Create(spaceId: null).Id;

        foreach (var message in new[] { "one", "two" })
        {
            var turn = Conversations.PostMessage(id, message)!.TurnId;
            _model.Answer(message, "reply");
            runner.Wake(id);

            await _store.UntilEndOfAsync(id, turn);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            while (runner.WorkingConversations > 0)
            {
                await Task.Delay(10, deadline.Token);
            }
        }
    }

    [Fact]
    public async Task Stopping_interrupts_the_running_turn_and_the_next_start_runs_what_was_queued()
    {
        var runner = Runner(_model);
        var id = Conversations.Create(spaceId: null).Id;
        var running = Conversations.PostMessage(id, "one")!.TurnId;
        var queued = Conversations.PostMessage(id, "two")!.TurnId;
        _model.ReplyTo("one").TryWrite("half a ");
        _model.Answer("two", "later");
        runner.Wake(id);
        await _store.UntilAsync(id, e => e.Type == EventTypes.MessageDelta);

        await runner.StopAsync().WaitAsync(TimeSpan.FromSeconds(10), Cancellation);
        runner.Wake(id);

        var stopped = _store.Events.Read(id, after: 0);
        Assert.Equal(new TurnCompletedData(running, TurnStatuses.Interrupted), TemporaryStore.Data<TurnCompletedData>(stopped[^1]));
        Assert.Contains(stopped, e => e.Type == EventTypes.MessageDelta);
        Assert.Equal(queued, Conversations.NextQueuedTurn(id)!.TurnId);

        Runner(_model).Wake(id);
        await _store.UntilEndOfAsync(id, queued);
    }

    [Fact]
    public async Task Cancelling_a_running_turn_interrupts_it_and_the_next_one_runs()
    {
        var runner = Runner(_model);
        var id = Conversations.Create(spaceId: null).Id;
        var running = Conversations.PostMessage(id, "one")!.TurnId;
        var next = Conversations.PostMessage(id, "two")!.TurnId;
        _model.ReplyTo("one").TryWrite("half a ");
        runner.Wake(id);
        await _store.UntilAsync(id, e => e.Type == EventTypes.MessageDelta);

        await runner.CancelAsync(id, running);
        var events = await _store.UntilEndOfAsync(id, running);
        _model.Answer("two", "later");
        var after = await _store.UntilEndOfAsync(id, next);
        var stored = _store.Events.Read(id, after: 0).Count;
        // Over already, so nothing more is said of it.
        await runner.CancelAsync(id, running);

        Assert.Equal(new TurnCompletedData(running, TurnStatuses.Interrupted), TemporaryStore.Data<TurnCompletedData>(events[^1]));
        Assert.Contains(events, e => e.Type == EventTypes.MessageDelta);
        Assert.Equal(new TurnCompletedData(next, TurnStatuses.Completed), TemporaryStore.Data<TurnCompletedData>(after[^1]));
        Assert.Equal(stored, _store.Events.Read(id, after: 0).Count);
    }

    [Fact]
    public async Task Cancelling_a_waiting_turn_ends_it_without_asking_the_model()
    {
        var runner = Runner(_model);
        var id = Conversations.Create(spaceId: null).Id;
        var running = Conversations.PostMessage(id, "one")!.TurnId;
        var waiting = Conversations.PostMessage(id, "two")!.TurnId;
        runner.Wake(id);
        await _store.UntilAsync(id, e => e.Type == EventTypes.TurnStarted);

        await runner.CancelAsync(id, waiting);

        var ended = _store.Events.Read(id, after: 0)[^1];
        Assert.Equal(new TurnCompletedData(waiting, TurnStatuses.Interrupted), TemporaryStore.Data<TurnCompletedData>(ended));
        _model.Answer("one", "reply");
        await _store.UntilEndOfAsync(id, running);
        await runner.StopAsync();
        Assert.Single(_model.Requests);
        Assert.Null(Conversations.NextQueuedTurn(id));
    }

    [Fact]
    public async Task A_turn_cancelled_just_as_it_was_about_to_start_is_not_answered()
    {
        var runner = Runner(_model);
        var id = Conversations.Create(spaceId: null).Id;
        var turn = Conversations.PostMessage(id, "one")!.TurnId;
        // Stands in for a cancel that lands between the worker picking the turn and starting it.
        Execute(
            """
            CREATE TRIGGER cancelled BEFORE UPDATE ON turns WHEN NEW.status = 'running'
            BEGIN
              UPDATE turns SET status = 'interrupted' WHERE id = NEW.id;
              SELECT RAISE(IGNORE);
            END
            """);

        runner.Wake(id);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        while (Conversations.NextQueuedTurn(id) is not null || runner.WorkingConversations > 0)
        {
            await Task.Delay(10, deadline.Token);
        }

        Assert.Empty(_model.Requests);
        Assert.Empty(_reports);
        Assert.Equal(turn, TemporaryStore.Data<TurnData>(_store.Events.Read(id, after: 0)[^1]).TurnId);
    }

    [Fact]
    public async Task A_turn_does_not_run_in_the_context_of_whoever_woke_its_conversation()
    {
        var caller = new AsyncLocal<string?>();
        var seenByTurn = new TaskCompletionSource<string?>();
        var runner = new TurnRunner(Conversations, _store.Agent(_model), () => DefaultModel, _ => seenByTurn.TrySetResult(caller.Value));
        _runners.Add(runner);
        var id = Conversations.Create(spaceId: null).Id;
        Conversations.PostMessage(id, "one");
        _model.Answer("one", "reply");

        caller.Value = "one request";
        runner.Wake(id);

        Assert.Null(await seenByTurn.Task.WaitAsync(TimeSpan.FromSeconds(10), Cancellation));
    }

    [Fact]
    public async Task Each_turn_is_given_the_conversation_up_to_its_own_message()
    {
        var runner = Runner(_model);
        var id = Conversations.Create(spaceId: null).Id;
        Conversations.PostMessage(id, "one");
        // Queued before the first reply exists, so stored ahead of it.
        var second = Conversations.PostMessage(id, "two")!.TurnId;
        var third = Conversations.PostMessage(id, "three")!.TurnId;
        _model.ReplyTo("one").Complete(new TimeoutException("model gave up"));
        _model.Answer("two", "second reply");
        _model.Answer("three", "third reply");

        runner.Wake(id);
        await _store.UntilEndOfAsync(id, third);

        // A message whose reply failed is still part of what was said, and is said to have got no answer.
        const string failed = "assistant [This request failed and got no answer.]";
        Assert.Equal(
            [["user one"], ["user one", failed, "user two"], ["user one", failed, "user two", "assistant second reply", "user three"]],
            _model.Requests.Select(request => request.Messages.Select(m => $"{m.Role} {m.Undated()}").ToArray()));
    }

    [Fact]
    public async Task A_turn_asks_the_conversations_model_or_the_default_and_records_what_it_used()
    {
        var runner = Runner(_model);
        var plain = Conversations.Create(spaceId: null).Id;
        var chosen = Conversations.Create(spaceId: null).Id;
        Execute($"UPDATE conversations SET model = 'test:chosen' WHERE id = '{chosen}'");
        _model.Usage = new ModelUsage(120, 30, 0.0004);
        _model.Answer("one", "reply");
        _model.Answer("two", "reply");

        foreach (var (conversation, message) in new[] { (plain, "one"), (chosen, "two") })
        {
            var turn = Conversations.PostMessage(conversation, message)!.TurnId;
            runner.Wake(conversation);
            await _store.UntilEndOfAsync(conversation, turn);
        }

        Assert.Equal([DefaultModel, "test:chosen"], _model.Requests.Select(request => request.Model));
        Assert.All(_model.Requests, request => Assert.Equal("Working in .", request.SystemPrompt));
        using var connection = _store.Database.Open();
        Assert.Equal(
            [(DefaultModel, 120L, 30L, 0.0004), ("test:chosen", 120L, 30L, 0.0004)],
            connection.Query<(string, long, long, double)>(
                "SELECT model, input_tokens, output_tokens, cost_usd FROM turns ORDER BY rowid"));
    }

    [Fact]
    public async Task A_reply_the_model_could_not_give_ends_the_turn_with_the_reason()
    {
        var runner = Runner(_model);
        var id = Conversations.Create(spaceId: null).Id;
        var refused = Conversations.PostMessage(id, "one")!.TurnId;
        var silent = Conversations.PostMessage(id, "two")!.TurnId;
        _model.ReplyTo("one").Complete(
            new ModelException(TurnErrorCodes.RateLimited, "Too fast.", providerMessage: "Wait a minute."));
        _model.ReplyTo("two").Complete();

        runner.Wake(id);

        var events = await _store.UntilEndOfAsync(id, silent);
        Assert.Equal(
            [
                new TurnCompletedData(
                    refused, TurnStatuses.Failed, new TurnError(TurnErrorCodes.RateLimited, "Too fast. The provider said: Wait a minute.")),
                new TurnCompletedData(
                    silent,
                    TurnStatuses.Failed,
                    new TurnError(TurnErrorCodes.EmptyReply, "The model returned no text (finish reason: stop).")),
            ],
            events.Where(e => e.Type == EventTypes.TurnCompleted).Select(TemporaryStore.Data<TurnCompletedData>));
        // An empty reply would otherwise be sent back to the model with every later turn.
        Assert.DoesNotContain(events, e => e.Type == EventTypes.MessageCompleted);
    }

    private static TurnError Internal => new(TurnErrorCodes.InternalError, "The service log has the details.");

    private void Execute(string sql)
    {
        using var connection = _store.Database.Open();
        connection.Execute(sql);
    }

    private TurnRunner Runner(IChatModel model)
    {
        var runner = new TurnRunner(Conversations, _store.Agent(model), () => DefaultModel, _reports.Enqueue);
        _runners.Add(runner);
        return runner;
    }
}
