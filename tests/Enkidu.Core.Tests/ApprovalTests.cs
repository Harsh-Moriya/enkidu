using System.Collections.Concurrent;
using System.Text.Json;
using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;
using static Enkidu.Core.Tests.ListedModel;

namespace Enkidu.Core.Tests;

public sealed class ApprovalTests : IAsyncLifetime
{
    private readonly TemporaryStore _store = new();
    private readonly List<TurnRunner> _runners = [];
    private readonly ConcurrentQueue<string> _ran = new();

    private ConversationStore Conversations => _store.Conversations;

    private ApprovalBroker Approvals => _store.Approvals;

    public ValueTask InitializeAsync()
    {
        _store.Rule = _ => ToolRule.Ask;
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var runner in _runners)
        {
            await runner.StopAsync();
        }

        _store.Dispose();
    }

    [Theory]
    [InlineData(ApprovalAnswers.Yes, ApprovalStatuses.Approved, true)]
    [InlineData(ApprovalAnswers.No, ApprovalStatuses.Denied, false)]
    public async Task A_call_waits_for_the_answer_and_runs_only_on_a_yes(string answer, string status, bool runs)
    {
        var model = new ListedModel([Act("call-1"), End], Says("Done."));
        var runner = Runner(model);
        var id = Conversations.Create(spaceId: null).Id;
        var turn = Post(runner, id);
        var asked = await UntilAskedAsync(id);
        Assert.Empty(_ran);

        var first = Approvals.Answer(id, asked.ApprovalId, answer);
        var second = Approvals.Answer(id, asked.ApprovalId, ApprovalAnswers.Yes);
        var events = await _store.UntilEndOfAsync(id, turn);

        Assert.Equal((ApprovalOutcome.Recorded, ApprovalOutcome.AlreadyResolved), (first, second));
        Assert.Equal((turn, "call-1", "act", "Act on call-1", true), (asked.TurnId, asked.CallId, asked.Tool, asked.Summary, asked.CanGrant));
        Assert.Equal(
            [EventTypes.ToolStarted, EventTypes.ApprovalRequested, EventTypes.ApprovalResolved, EventTypes.ToolCompleted],
            events.Select(e => e.Type).SkipWhile(type => type != EventTypes.ToolStarted).Take(4));
        Assert.Equal(new ApprovalResolvedData(asked.ApprovalId, turn, status, ForChat: false), Resolved(events));
        var result = TemporaryStore.Data<ToolCompletedData>(events.Single(e => e.Type == EventTypes.ToolCompleted));
        Assert.Equal((!runs, runs ? "acted" : "The user declined this call."), (result.Failed, result.Content));
        Assert.Equal(runs ? 1 : 0, _ran.Count);
        Assert.Equal(TurnStatuses.Completed, TemporaryStore.Data<TurnCompletedData>(events[^1]).Status);
    }

    [Fact]
    public async Task A_question_nobody_answers_within_its_limit_is_declined_and_the_turn_goes_on()
    {
        var asked = new List<Guid>();
        var id = Conversations.Create(spaceId: null).Id;
        _store.ApprovalLimit = root =>
        {
            asked.Add(root);
            return TimeSpan.FromMilliseconds(150);
        };
        var runner = Runner(new ListedModel([Act("call-1"), End], Says("Done.")));

        var turn = Post(runner, id);
        var question = await UntilAskedAsync(id);
        var events = await _store.UntilEndOfAsync(id, turn);
        var late = Approvals.Answer(id, question.ApprovalId, ApprovalAnswers.Yes);

        Assert.Equal([id], asked);
        Assert.Equal(new ApprovalResolvedData(question.ApprovalId, turn, ApprovalStatuses.Expired, ForChat: false), Resolved(events));
        var result = TemporaryStore.Data<ToolCompletedData>(events.Single(e => e.Type == EventTypes.ToolCompleted));
        Assert.Equal((true, "Nobody answered in time, so this call was declined."), (result.Failed, result.Content));
        Assert.Equal(TurnStatuses.Completed, TemporaryStore.Data<TurnCompletedData>(events[^1]).Status);
        Assert.Equal(ApprovalOutcome.AlreadyResolved, late);
        Assert.Empty(_ran);
        Assert.False(Approvals.IsWaiting(question.ApprovalId));
    }

    [Fact]
    public async Task A_question_answered_within_its_limit_is_not_declined()
    {
        _store.ApprovalLimit = _ => TimeSpan.FromMinutes(10);
        var runner = Runner(new ListedModel([Act("call-1"), End], Says("Done.")));
        var id = Conversations.Create(spaceId: null).Id;
        var turn = Post(runner, id);
        var question = await UntilAskedAsync(id);
        var waiting = Approvals.IsWaiting(question.ApprovalId);
        var listed = Conversations.PendingApprovals().Select(row => row.ApprovalId).ToArray();

        Approvals.Answer(id, question.ApprovalId, ApprovalAnswers.Yes);
        var events = await _store.UntilEndOfAsync(id, turn);

        Assert.True(waiting);
        Assert.Equal([question.ApprovalId], listed);
        Assert.Equal(ApprovalStatuses.Approved, Resolved(events).Status);
        Assert.Single(_ran);
        Assert.Empty(Conversations.PendingApprovals());
    }

    [Fact]
    public async Task An_approval_that_was_answered_is_not_expired_afterwards_and_one_that_is_unknown_is_not_either()
    {
        var runner = Runner(new ListedModel([Act("call-1"), End], Says("Done.")));
        var id = Conversations.Create(spaceId: null).Id;
        Post(runner, id);
        var question = await UntilAskedAsync(id);

        Approvals.Answer(id, question.ApprovalId, ApprovalAnswers.No);

        Assert.False(Conversations.ExpireApproval(question.ApprovalId));
        Assert.False(Conversations.ExpireApproval(Guid.CreateVersion7()));
    }

    [Fact]
    public async Task A_tool_allowed_for_the_chat_is_not_asked_about_there_again()
    {
        var model = new ListedModel([Act("call-1"), Act("call-2"), End], Says("Done."), [Act("call-3"), End], Says("Done."));
        var runner = Runner(model);
        var id = Conversations.Create(spaceId: null).Id;
        var first = Post(runner, id);
        var asked = await UntilAskedAsync(id);

        Approvals.Answer(id, asked.ApprovalId, ApprovalAnswers.YesForChat);
        var events = await _store.UntilEndOfAsync(id, first);
        var later = await _store.UntilEndOfAsync(id, Post(runner, id));

        Assert.True(Resolved(events).ForChat);
        Assert.Single(later, e => e.Type == EventTypes.ApprovalRequested);
        Assert.Equal(3, _ran.Count);
        // Another chat has made no such allowance.
        var other = Conversations.Create(spaceId: null).Id;
        Assert.False(Conversations.HasGrant(other, "act"));
        Assert.False(Conversations.HasGrant(id, "other"));
    }

    [Fact]
    public async Task A_call_that_is_always_asked_about_is_asked_every_time_and_cannot_allow_the_tool_for_the_chat()
    {
        var model = new ListedModel([Act("call-1"), Act("call-2"), End], Says("Done."));
        var runner = Runner(model, mustAsk: true, askEvenIfGranted: true);
        var id = Conversations.Create(spaceId: null).Id;
        var turn = Post(runner, id);
        var first = await UntilAskedAsync(id);

        // An answer that would allow the tool for the chat is taken as a plain yes, as it would allow the tool's other calls.
        Approvals.Answer(id, first.ApprovalId, ApprovalAnswers.YesForChat);
        var requests = 0;
        var asked = await _store.UntilAsync(id, e => e.Type == EventTypes.ApprovalRequested && ++requests == 2);
        var second = TemporaryStore.Data<ApprovalRequestedData>(asked[^1]);
        Approvals.Answer(id, second.ApprovalId, ApprovalAnswers.Yes);
        var events = await _store.UntilEndOfAsync(id, turn);

        Assert.False(first.CanGrant);
        Assert.False(Conversations.HasGrant(id, "act"));
        Assert.All(events.Where(e => e.Type == EventTypes.ApprovalResolved), e => Assert.False(TemporaryStore.Data<ApprovalResolvedData>(e).ForChat));
        Assert.Equal("call-2", second.CallId);
        Assert.Equal(2, _ran.Count);
    }

    [Theory]
    [InlineData(ToolRule.Allow, false, false, true)]
    [InlineData(ToolRule.Allow, true, true, false)]
    [InlineData(ToolRule.Ask, false, true, false)]
    [InlineData(ToolRule.Deny, false, false, false)]
    [InlineData(ToolRule.Deny, true, false, false)]
    public async Task The_policy_and_what_the_call_would_do_decide_whether_it_is_asked_about(
        ToolRule rule, bool mustAsk, bool asks, bool runsUnasked)
    {
        _store.Rule = _ => rule;
        var model = new ListedModel([Act("call-1"), End], Says("Done."));
        var runner = Runner(model, mustAsk);
        var id = Conversations.Create(spaceId: null).Id;
        var turn = Post(runner, id);

        var events = await _store.UntilAsync(
            id, e => e.Type is EventTypes.ApprovalRequested or EventTypes.TurnCompleted);

        Assert.Equal(asks, events[^1].Type == EventTypes.ApprovalRequested);
        Assert.Equal(runsUnasked ? 1 : 0, _ran.Count);
        if (rule == ToolRule.Deny)
        {
            Assert.Contains("policy does not allow act", model.Requests.Last().Messages[^1].Content);
        }
        else if (asks)
        {
            await runner.CancelAsync(id, turn);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_turn_that_ends_while_waiting_lets_the_question_lapse(bool serviceStops)
    {
        var model = new ListedModel([Act("call-1"), End], Says("Done."));
        var runner = Runner(model);
        var id = Conversations.Create(spaceId: null).Id;
        var turn = Post(runner, id);
        var asked = await UntilAskedAsync(id);

        if (serviceStops)
        {
            await runner.StopAsync();
        }
        else
        {
            await runner.CancelAsync(id, turn);
        }

        var events = await _store.UntilEndOfAsync(id, turn);
        Assert.Equal(new ApprovalResolvedData(asked.ApprovalId, turn, ApprovalStatuses.Expired, ForChat: false), Resolved(events));
        Assert.Equal(EventTypes.ApprovalResolved, events[^2].Type);
        Assert.Equal(TurnStatuses.Interrupted, TemporaryStore.Data<TurnCompletedData>(events[^1]).Status);
        Assert.Equal(ApprovalOutcome.AlreadyResolved, Approvals.Answer(id, asked.ApprovalId, ApprovalAnswers.Yes));
        Assert.Empty(_ran);
    }

    [Fact]
    public void A_question_left_by_a_service_that_died_lapses_when_the_next_one_starts()
    {
        var id = Conversations.Create(spaceId: null).Id;
        var turn = Conversations.PostMessage(id, "one")!.TurnId;
        Conversations.StartTurn(id, turn, "test:default");
        var approval = new ApprovalRequestedData(Guid.CreateVersion7(), turn, "call-1", "act", "Act");
        Conversations.RequestApproval(id, approval);

        Conversations.InterruptRunningTurns();

        using var connection = _store.Database.Open();
        Assert.Equal(
            (ApprovalStatuses.Expired, 1L),
            connection.QuerySingle<(string, long)>("SELECT status, decided_at IS NOT NULL FROM approvals"));
        Assert.Equal(ApprovalStatuses.Expired, Resolved(_store.Events.Read(id, after: 0)).Status);
    }

    [Fact]
    public async Task An_answer_must_name_the_conversation_that_asked()
    {
        var runner = Runner(new ListedModel([Act("call-1"), End], Says("Done.")));
        var id = Conversations.Create(spaceId: null).Id;
        var other = Conversations.Create(spaceId: null).Id;
        var turn = Post(runner, id);
        var asked = await UntilAskedAsync(id);

        Assert.Equal(ApprovalOutcome.Unknown, Approvals.Answer(other, asked.ApprovalId, ApprovalAnswers.Yes));
        Assert.Equal(ApprovalOutcome.Unknown, Approvals.Answer(id, Guid.CreateVersion7(), ApprovalAnswers.Yes));
        Assert.Empty(_ran);
        await runner.CancelAsync(id, turn);
    }

    [Fact]
    public async Task A_policy_that_cannot_be_read_fails_the_turn_and_runs_nothing()
    {
        _store.Rule = _ => throw new InvalidDataException("default.yaml is wrong at line 3.");
        var runner = Runner(new ListedModel([Act("call-1"), End]));
        var id = Conversations.Create(spaceId: null).Id;

        var events = await _store.UntilEndOfAsync(id, Post(runner, id));

        Assert.Equal(
            new TurnError(TurnErrorCodes.InvalidPolicy, "default.yaml is wrong at line 3."),
            TemporaryStore.Data<TurnCompletedData>(events[^1]).Error);
        Assert.Empty(_ran);
    }

    private static ModelOutput Act(string callId) => Calls(callId, "act", $$"""{"on":"{{callId}}"}""");

    private static ReplyEnd End => new("tool_calls", null);

    private static ApprovalResolvedData Resolved(IEnumerable<ConversationEvent> events) =>
        TemporaryStore.Data<ApprovalResolvedData>(events.Single(e => e.Type == EventTypes.ApprovalResolved));

    private Guid Post(TurnRunner runner, Guid conversationId)
    {
        var turn = Conversations.PostMessage(conversationId, "go")!.TurnId;
        runner.Wake(conversationId);
        return turn;
    }

    private async Task<ApprovalRequestedData> UntilAskedAsync(Guid conversationId)
    {
        var events = await _store.UntilAsync(conversationId, e => e.Type == EventTypes.ApprovalRequested);
        return TemporaryStore.Data<ApprovalRequestedData>(events[^1]);
    }

    private TurnRunner Runner(IChatModel model, bool mustAsk = false, bool askEvenIfGranted = false)
    {
        var act = new Tool(
            new ToolDefinition("act", "Acts.", JsonElement.Parse("""{"type":"object"}""")),
            (arguments, _) => new ToolIntent($"Act on {arguments.GetProperty("on").GetString()}", mustAsk, askEvenIfGranted),
            (arguments, _, _) =>
            {
                _ran.Enqueue(arguments.GetRawText());
                return Task.FromResult<ToolOutput>("acted");
            });
        var runner = new TurnRunner(Conversations, _store.Agent(model, act), () => "test:default", _ => { });
        _runners.Add(runner);
        return runner;
    }
}
