using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Conversations;

namespace Enkidu.Core.Tests;

public sealed class ConversationStoreTests : IDisposable
{
    private readonly TemporaryStore _store = new();

    public void Dispose() => _store.Dispose();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private ConversationStore Conversations => _store.Conversations;

    [Fact]
    public void Posting_a_message_records_it_and_queues_a_turn()
    {
        var first = Conversations.Create(spaceId: null).Id;
        var second = Conversations.Create(spaceId: Guid.CreateVersion7()).Id;

        var posted = Conversations.PostMessage(first, "hello")!;
        Conversations.PostMessage(second, "elsewhere");

        var events = _store.Events.Read(first, after: 0);
        Assert.Equal([(1, EventTypes.MessageCreated), (2, EventTypes.TurnQueued)], events.Select(e => ((int)e.Seq, e.Type)));
        Assert.Equal(
            new MessageData(posted.MessageId, posted.TurnId, MessageRoles.User, "hello"),
            TemporaryStore.Data<MessageData>(events[0]));
        Assert.Equal(new QueuedTurn(posted.TurnId, null, null, null), Conversations.NextQueuedTurn(first));
        Assert.Equal([1L, 2L], _store.Events.Read(second, after: 0).Select(e => e.Seq));
    }

    [Fact]
    public async Task Whoever_listens_to_the_log_hears_each_event_and_the_last_follower_leaving_a_chat_and_followers_are_counted()
    {
        var chat = Conversations.Create(spaceId: null).Id;
        var heard = new List<string>();
        var left = new List<Guid>();
        _store.Events.Appended += appended => heard.Add($"{appended.ConversationId == chat}:{appended.Type}");
        _store.Events.Unwatched += left.Add;

        Conversations.PostMessage(chat, "hello");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        await using var first = _store.Events.FollowAsync(chat, after: 0, deadline.Token).GetAsyncEnumerator(Cancellation);
        await using var second = _store.Events.FollowAsync(chat, after: 0, deadline.Token).GetAsyncEnumerator(Cancellation);
        await first.MoveNextAsync();
        await second.MoveNextAsync();
        var counted = _store.Events.Followers(chat);
        await first.DisposeAsync();
        var afterFirst = (_store.Events.Followers(chat), left.Count);
        await second.DisposeAsync();

        Assert.Equal([$"True:{EventTypes.MessageCreated}", $"True:{EventTypes.TurnQueued}"], heard);
        Assert.Equal(2, counted);
        Assert.Equal((1, 0), afterFirst);
        Assert.Equal([chat], left);
        Assert.Equal(0, _store.Events.Followers(chat));
    }

    [Fact]
    public void A_message_added_while_a_turn_is_running_waits_for_it()
    {
        var chat = Conversations.Create(spaceId: null).Id;
        var running = Conversations.PostMessage(chat, "first")!;
        Conversations.StartTurn(chat, running.TurnId, "test:model");
        var later = Conversations.PostMessage(chat, "second")!;

        Assert.Null(Conversations.NextQueuedTurn(chat));

        Conversations.AbandonTurn(chat, running.TurnId, TurnStatuses.Interrupted);

        Assert.Equal(later.TurnId, Conversations.NextQueuedTurn(chat)!.TurnId);
    }

    // Left as an unanswered message, a model takes the request as still wanted and does it beside the next one.
    [Theory]
    [InlineData(TurnStatuses.Interrupted, "[Stopped before it was finished. Do not carry it on unless asked.]")]
    [InlineData(TurnStatuses.Failed, "[This request failed and got no answer.]")]
    public void A_turn_that_did_not_finish_is_said_to_be_so_after_its_messages(string status, string note)
    {
        var chat = Conversations.Create(spaceId: null).Id;
        var first = Conversations.PostMessage(chat, "write a long story")!.TurnId;
        Conversations.StartTurn(chat, first, "test:model");
        Conversations.AbandonTurn(chat, first, status);
        var next = Conversations.PostMessage(chat, "what is two and two")!.TurnId;

        var history = Conversations.History(chat, next);
        var summarised = Conversations.UnsummarizedTurns(chat, next).Turns;

        Assert.Equal(
            [("user", "write a long story"), ("assistant", note), ("user", "what is two and two")],
            history.Select(message => (message.Role, message.Content)));
        Assert.Equal(["write a long story", note], Assert.Single(summarised).Messages.Select(message => message.Content));
    }

    // The model has no clock: what it reads in an old message must not become the time now.
    [Fact]
    public void The_model_is_told_when_each_message_to_it_was_sent_and_is_told_the_same_later()
    {
        var clock = new KolkataClock { Now = new(2026, 12, 26, 10, 57, 0, TimeSpan.Zero) };
        var store = new ConversationStore(_store.Database, new EventLog(_store.Database, clock), clock, _store.Images);
        var chat = store.Create(spaceId: null).Id;
        var first = store.PostMessage(chat, "what time is it")!.TurnId;
        store.StartTurn(chat, first, "test:model");
        store.CompleteTurn(chat, new MessageData(Guid.CreateVersion7(), first, MessageRoles.Assistant, "Just before half past four."), usage: null);
        clock.Now = clock.Now.AddMinutes(9);
        var next = store.PostMessage(chat, "and now?")!.TurnId;

        var given = store.Prompt(chat, next).Messages.Select(message => message.Content).ToList();
        clock.Now = clock.Now.AddDays(1);

        Assert.Equal(
            [
                "[Sent Saturday 2026-12-26 16:27, Asia/Kolkata (UTC+05:30)]\nwhat time is it",
                "Just before half past four.",
                "[Sent Saturday 2026-12-26 16:36, Asia/Kolkata (UTC+05:30)]\nand now?",
            ],
            given);
        Assert.Equal(given, store.Prompt(chat, next).Messages.Select(message => message.Content));
        // What was stored, which the user reads, stays as it was written.
        Assert.Equal(["what time is it", "Just before half past four.", "and now?"], store.History(chat, next).Select(message => message.Content));
    }

    private sealed class KolkataClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
    }

    [Fact]
    public void A_message_for_an_unknown_conversation_is_not_stored()
    {
        var unknown = Guid.CreateVersion7();

        Assert.Null(Conversations.PostMessage(unknown, "hello"));

        Assert.Empty(_store.Events.Read(unknown, after: 0));
        Assert.False(Conversations.Exists(unknown));
    }

    [Fact]
    public void Completing_a_reply_replaces_its_chunks_and_never_reuses_their_numbers()
    {
        var id = Conversations.Create(spaceId: null).Id;
        var turn = Conversations.PostMessage(id, "hello")!.TurnId;
        var reply = new MessageData(Guid.CreateVersion7(), turn, MessageRoles.Assistant, "hi there");
        Conversations.StartTurn(id, turn, "test:model");
        Conversations.AppendReplyChunk(id, new MessageDeltaData(reply.MessageId, turn, "hi "));
        Conversations.AppendReplyChunk(id, new MessageDeltaData(reply.MessageId, turn, "there"));

        Conversations.CompleteTurn(id, reply, usage: null);

        var events = _store.Events.Read(id, after: 0);
        Assert.Equal([1L, 2L, 3L, 6L, 7L], events.Select(e => e.Seq));
        Assert.Equal(reply, TemporaryStore.Data<MessageData>(events[3]));
        Assert.Equal(new TurnCompletedData(turn, TurnStatuses.Completed), TemporaryStore.Data<TurnCompletedData>(events[4]));
        Assert.Null(Conversations.NextQueuedTurn(id));
        using var connection = _store.Database.Open();
        Assert.Equal(
            ["hello", "hi there"],
            connection.Query<string>("SELECT content FROM messages ORDER BY rowid"));

        Conversations.PostMessage(id, "again");
        Assert.Equal([8L, 9L], _store.Events.Read(id, after: 7).Select(e => e.Seq));
    }

    [Fact]
    public void Chunks_of_an_abandoned_reply_survive_a_later_completed_one()
    {
        var id = Conversations.Create(spaceId: null).Id;
        var failed = Conversations.PostMessage(id, "one")!.TurnId;
        Conversations.StartTurn(id, failed, "test:model");
        Conversations.AppendReplyChunk(id, new MessageDeltaData(Guid.CreateVersion7(), failed, "partial"));
        Conversations.AbandonTurn(id, failed, TurnStatuses.Failed);
        var next = Conversations.PostMessage(id, "two")!.TurnId;
        var reply = new MessageData(Guid.CreateVersion7(), next, MessageRoles.Assistant, "whole");
        Conversations.StartTurn(id, next, "test:model");
        Conversations.AppendReplyChunk(id, new MessageDeltaData(reply.MessageId, next, "whole"));

        Conversations.CompleteTurn(id, reply, usage: null);

        var kept = Assert.Single(_store.Events.Read(id, after: 0), e => e.Type == EventTypes.MessageDelta);
        Assert.Equal("partial", TemporaryStore.Data<MessageDeltaData>(kept).Text);
    }

    [Fact]
    public void A_turn_is_started_or_cancelled_while_waiting_but_never_both()
    {
        var id = Conversations.Create(spaceId: null).Id;
        var cancelled = Conversations.PostMessage(id, "one")!.TurnId;
        var started = Conversations.PostMessage(id, "two")!.TurnId;

        Assert.True(Conversations.CancelQueuedTurn(id, cancelled));
        // As a worker would that had picked the turn just before it was cancelled.
        Assert.False(Conversations.StartTurn(id, cancelled, "test:model"));
        Assert.True(Conversations.StartTurn(id, started, "test:model"));
        Assert.False(Conversations.CancelQueuedTurn(id, started));

        Assert.Equal(
            [(EventTypes.TurnCompleted, cancelled), (EventTypes.TurnStarted, started)],
            _store.Events.Read(id, after: 0).Skip(4).Select(e => (e.Type, e.Data.GetProperty("turnId").GetGuid())));
    }

    [Fact]
    public void Turns_left_running_are_interrupted_and_waiting_ones_stay_queued()
    {
        var id = Conversations.Create(spaceId: null).Id;
        var running = Conversations.PostMessage(id, "one")!.TurnId;
        var waiting = Conversations.PostMessage(id, "two")!.TurnId;
        Conversations.StartTurn(id, running, "test:model");

        Conversations.InterruptRunningTurns();

        var last = _store.Events.Read(id, after: 0)[^1];
        Assert.Equal(new TurnCompletedData(running, TurnStatuses.Interrupted), TemporaryStore.Data<TurnCompletedData>(last));
        Assert.Equal(waiting, Conversations.NextQueuedTurn(id)!.TurnId);
        Assert.Equal([id], Conversations.ConversationsWithQueuedTurns());
    }

    [Fact]
    public async Task Followers_joining_while_events_are_written_receive_each_one_once_and_in_order()
    {
        const int Chunks = 300;
        const long LastSeq = Chunks + 3;
        var id = Conversations.Create(spaceId: null).Id;
        var turn = Conversations.PostMessage(id, "hello")!.TurnId;
        Conversations.StartTurn(id, turn, "test:model");
        var message = Guid.CreateVersion7();

        var writer = Task.Run(
            () =>
            {
                for (var i = 0; i < Chunks; i++)
                {
                    Conversations.AppendReplyChunk(id, new MessageDeltaData(message, turn, "x"));
                }
            },
            Cancellation);
        var followers = new List<Task<List<long>>>();
        while (!writer.IsCompleted && followers.Count < 40)
        {
            followers.Add(CollectAsync(id, after: followers.Count % 3, LastSeq));
            await Task.Delay(1, Cancellation);
        }

        await writer;
        followers.Add(CollectAsync(id, after: 0, LastSeq));

        for (var i = 0; i < followers.Count; i++)
        {
            var seen = await followers[i].WaitAsync(TimeSpan.FromSeconds(30), Cancellation);
            var after = i == followers.Count - 1 ? 0 : i % 3;
            Assert.Equal(Enumerable.Range(after + 1, (int)LastSeq - after).Select(n => (long)n), seen);
        }
    }

    [Fact]
    public async Task A_follower_that_leaves_does_not_cut_off_the_others()
    {
        var id = Conversations.Create(spaceId: null).Id;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        await using var staying = _store.Events.FollowAsync(id, after: 0, deadline.Token).GetAsyncEnumerator(Cancellation);
        var first = staying.MoveNextAsync();
        await using (var leaving = _store.Events.FollowAsync(id, after: 0, deadline.Token).GetAsyncEnumerator(Cancellation))
        {
            var arrived = leaving.MoveNextAsync();
            Conversations.PostMessage(id, "one");
            Assert.True(await arrived);
        }

        Conversations.PostMessage(id, "two");

        Assert.True(await first);
        var seen = new List<long> { staying.Current.Seq };
        while (seen.Count < 4 && await staying.MoveNextAsync())
        {
            seen.Add(staying.Current.Seq);
        }

        Assert.Equal([1L, 2L, 3L, 4L], seen);
    }

    [Fact]
    public async Task Closing_the_log_ends_followers_and_later_ones_see_only_what_is_stored()
    {
        var id = Conversations.Create(spaceId: null).Id;
        var early = CollectAsync(id, after: 0, until: long.MaxValue);
        Conversations.PostMessage(id, "hello");

        _store.Events.Close();

        Assert.Equal([1L, 2L], await early.WaitAsync(TimeSpan.FromSeconds(10), Cancellation));
        Assert.Equal([2L], await CollectAsync(id, after: 1, until: long.MaxValue).WaitAsync(TimeSpan.FromSeconds(10), Cancellation));
    }

    private Task<List<long>> CollectAsync(Guid id, long after, long until) => Task.Run(
        async () =>
        {
            var seen = new List<long>();
            await foreach (var entry in _store.Events.FollowAsync(id, after, Cancellation))
            {
                seen.Add(entry.Seq);
                if (entry.Seq >= until)
                {
                    break;
                }
            }

            return seen;
        },
        Cancellation);
}
