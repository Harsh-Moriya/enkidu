using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tests;

public sealed class UsageLogTests : IDisposable
{
    private readonly TemporaryStore _store = new();
    private readonly ManualTime _time = new(new DateTimeOffset(2026, 3, 4, 12, 0, 0, TimeSpan.Zero));

    private UsageLog Log => new(_store.Database, _time);

    public void Dispose() => _store.Dispose();

    [Fact]
    public void A_call_is_recorded_with_its_chats_agent_and_what_the_provider_reported()
    {
        var agent = Guid.CreateVersion7();
        var chat = _store.Conversations.Create(spaceId: null, workingDirectory: null, agent);

        Log.Record(chat.Id, turnId: null, UsagePurposes.Title, "p:cheap", new ModelUsage(100, 8, 0.0002, CachedTokens: 40));

        using var connection = _store.Database.Open();
        var row = connection.QuerySingle<(string Agent, string Purpose, string Model, long In, long Out, long Cached, double Cost)>(
            "SELECT agent_id, purpose, model, input_tokens, output_tokens, cached_tokens, cost_usd FROM usage");
        Assert.Equal((agent, UsagePurposes.Title, "p:cheap", 100L, 8L, 40L, 0.0002), (Guid.Parse(row.Agent), row.Purpose, row.Model, row.In, row.Out, row.Cached, row.Cost));
    }

    [Fact]
    public void What_a_run_spent_is_what_was_charged_or_else_the_list_price_and_includes_work_handed_on_from_its_chat()
    {
        var chat = _store.Conversations.Create(spaceId: null);
        var child = _store.Conversations.Create(spaceId: null);
        var run = LinkRun(chat.Id);
        using (var connection = _store.Database.Open())
        {
            connection.Execute("UPDATE conversations SET parent_id = @parent WHERE id = @child", new { parent = chat.Id, child = child.Id });
        }

        Log.Record(chat.Id, turnId: null, UsagePurposes.Reply, "claude:haiku", new ModelUsage(10, 1, 0.25));
        Log.Record(child.Id, turnId: null, UsagePurposes.Reply, "claude:haiku", new ModelUsage(10, 1, null, ListCostUsd: 0.5));
        Log.Record(child.Id, turnId: null, UsagePurposes.Reply, "other:model", new ModelUsage(10, 1, null));
        // A chat that no run is behind belongs to no run.
        Log.Record(_store.Conversations.Create(spaceId: null).Id, turnId: null, UsagePurposes.Reply, "p:m", new ModelUsage(10, 1, 9));
        using (var connection = _store.Database.Open())
        {
            connection.Execute("DELETE FROM conversations WHERE id = @id", new { id = child.Id });
        }

        Assert.Equal(0.75, Log.RunSpend(run), precision: 6);
    }

    [Fact]
    public void What_all_runs_spent_in_a_day_leaves_out_other_days_and_chats_no_run_is_behind()
    {
        var chat = _store.Conversations.Create(spaceId: null);
        LinkRun(chat.Id);
        var other = _store.Conversations.Create(spaceId: null);
        Log.Record(chat.Id, turnId: null, UsagePurposes.Reply, "p:m", new ModelUsage(1, 1, 1.5));
        Log.Record(other.Id, turnId: null, UsagePurposes.Reply, "p:m", new ModelUsage(1, 1, 7));
        _time.Set(_time.GetUtcNow().AddDays(1));
        Log.Record(chat.Id, turnId: null, UsagePurposes.Reply, "p:m", new ModelUsage(1, 1, 2));

        Assert.Equal(
            (2.0, 1.5),
            (Log.RunsSpendOnDayOf(_time.GetUtcNow()), Log.RunsSpendOnDayOf(_time.GetUtcNow().AddDays(-1))));
    }

    [Fact]
    public void A_day_is_that_of_the_time_zone_set()
    {
        // Far enough from any computer's own zone that the day differs.
        _time.Zone = TimeZoneInfo.FindSystemTimeZoneById("Pacific/Kiritimati");
        var chat = _store.Conversations.Create(spaceId: null);
        LinkRun(chat.Id);
        _time.Set(new DateTimeOffset(2026, 3, 1, 11, 0, 0, TimeSpan.Zero));
        Log.Record(chat.Id, turnId: null, UsagePurposes.Reply, "p:m", new ModelUsage(1, 1, 1.5));

        var days = Log.Summarize(UsageDimensions.Day, new DateOnly(2026, 3, 2), new DateOnly(2026, 3, 2)).Groups;

        Assert.Equal("2026-03-02", Assert.Single(days).Key);
        // Noon UTC is already the next day there.
        Assert.Equal(
            (1.5, 0.0),
            (Log.RunsSpendOnDayOf(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero)),
             Log.RunsSpendOnDayOf(new DateTimeOffset(2026, 3, 2, 12, 0, 0, TimeSpan.Zero))));
    }

    private Guid LinkRun(Guid conversationId)
    {
        var run = Guid.CreateVersion7();
        using var connection = _store.Database.Open();
        connection.Execute(
            "INSERT INTO task_runs (id, task_id, conversation_id, status, created_at) VALUES (@run, @task, @conversationId, 'running', @now)",
            new { run, task = Guid.CreateVersion7(), conversationId, now = _time.GetUtcNow() });
        return run;
    }

    [Fact]
    public void A_reply_step_is_recorded_with_the_turns_model_in_the_same_write_as_the_reply()
    {
        var chat = _store.Conversations.Create(spaceId: null);
        var turn = _store.Conversations.PostMessage(chat.Id, "hello")!.TurnId;
        using (var connection = _store.Database.Open())
        {
            connection.Execute("UPDATE turns SET model = 'p:chosen' WHERE id = @turn", new { turn });
        }

        _store.Conversations.CompleteTurn(
            chat.Id, new MessageData(Guid.CreateVersion7(), turn, MessageRoles.Assistant, "Hi."), new ModelUsage(10, 2, null));

        var (groups, total) = Log.Summarize(UsageDimensions.Model, RealToday, RealToday);
        var group = Assert.Single(groups);
        Assert.Equal(("p:chosen", 1L, 10L, 2L, 1L), (group.Key, group.Calls, group.InputTokens, group.OutputTokens, group.UnpricedCalls));
        Assert.Equal(1, total.Calls);
    }

    [Fact]
    public void A_reply_the_provider_gives_no_usage_for_leaves_no_row()
    {
        var chat = _store.Conversations.Create(spaceId: null);
        var turn = _store.Conversations.PostMessage(chat.Id, "hello")!.TurnId;

        _store.Conversations.CompleteTurn(chat.Id, new MessageData(Guid.CreateVersion7(), turn, MessageRoles.Assistant, "Hi."), usage: null);

        Assert.Equal(0, Log.Summarize(UsageDimensions.Day, RealToday, RealToday).Total.Calls);
    }

    [Fact]
    public void Calls_are_added_up_by_each_thing_they_can_be_grouped_by()
    {
        var writer = Guid.CreateVersion7();
        var lead = _store.Conversations.Create(spaceId: null);
        var named = _store.Conversations.Create(spaceId: null, workingDirectory: null, writer);
        _store.Library.NameIfUnnamed(lead.Id, "Planning");
        Log.Record(lead.Id, null, UsagePurposes.Reply, "p:z-big", new ModelUsage(1000, 100, 0.01, 200));
        Log.Record(lead.Id, null, UsagePurposes.Title, "p:small", new ModelUsage(50, 5, 0.0001));
        Log.Record(named.Id, null, UsagePurposes.Reply, "p:z-big", new ModelUsage(300, 30, 0.003));

        var day = Log.Summarize(UsageDimensions.Day, Today, Today);
        var agent = Log.Summarize(UsageDimensions.Agent, Today, Today).Groups;
        var model = Log.Summarize(UsageDimensions.Model, Today, Today).Groups;
        var chat = Log.Summarize(UsageDimensions.Chat, Today, Today).Groups;
        var purpose = Log.Summarize(UsageDimensions.Purpose, Today, Today).Groups;

        Assert.Equal(Today.ToString("yyyy-MM-dd"), Assert.Single(day.Groups).Key);
        Assert.Equal((3L, 1350L, 135L, 200L, 0.0131), (day.Total.Calls, day.Total.InputTokens, day.Total.OutputTokens, day.Total.CachedTokens, Math.Round(day.Total.CostUsd!.Value, 6)));
        Assert.Equal([("", 2L), (writer.ToString(), 1L)], agent.Select(group => (group.Key, group.Calls)));
        Assert.Equal([("p:z-big", 2L), ("p:small", 1L)], model.Select(group => (group.Key, group.Calls)));
        Assert.Equal([(lead.Id.ToString(), "Planning", 2L), (named.Id.ToString(), null, 1L)], chat.Select(group => (group.Key, group.Label, group.Calls)));
        Assert.Equal([("reply", 2L), ("title", 1L)], purpose.Select(group => (group.Key, group.Calls)));
    }

    [Fact]
    public void A_sum_is_of_the_priced_calls_and_counts_the_others_and_is_none_when_no_call_is_priced()
    {
        var chat = _store.Conversations.Create(spaceId: null);
        Log.Record(chat.Id, null, UsagePurposes.Reply, "p:priced", new ModelUsage(10, 1, 0.5));
        Log.Record(chat.Id, null, UsagePurposes.Reply, "p:free", new ModelUsage(10, 1, null));
        Log.Record(chat.Id, null, UsagePurposes.Reply, "p:free", new ModelUsage(10, 1, null));

        var (groups, total) = Log.Summarize(UsageDimensions.Model, Today, Today);

        Assert.Equal(("p:free", null, 2L), (groups[0].Key, groups[0].CostUsd, groups[0].UnpricedCalls));
        Assert.Equal(("p:priced", 0.5, 0L), (groups[1].Key, groups[1].CostUsd, groups[1].UnpricedCalls));
        Assert.Equal((0.5, 2L), (total.CostUsd, total.UnpricedCalls));
    }

    [Fact]
    public void Days_are_those_of_the_computers_local_time_and_the_range_includes_both_ends()
    {
        var chat = _store.Conversations.Create(spaceId: null);
        var instants = new[] { new DateTimeOffset(2026, 3, 1, 23, 30, 0, TimeSpan.Zero), new DateTimeOffset(2026, 3, 3, 0, 30, 0, TimeSpan.Zero), new DateTimeOffset(2026, 3, 6, 12, 0, 0, TimeSpan.Zero) };
        foreach (var instant in instants)
        {
            _time.Set(instant);
            Log.Record(chat.Id, null, UsagePurposes.Reply, "p:m", new ModelUsage(instant.Day == 6 ? 500 : 1, 1, 0.1));
        }

        var local = instants.Select(instant => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, TimeZoneInfo.Local).DateTime)).ToArray();
        var all = Log.Summarize(UsageDimensions.Day, local[0], local[2]).Groups;
        var middle = Log.Summarize(UsageDimensions.Day, local[1], local[1]);
        var none = Log.Summarize(UsageDimensions.Day, local[2].AddDays(1), local[2].AddDays(5));

        Assert.Equal(local.Select(day => day.ToString("yyyy-MM-dd")), all.Select(group => group.Key));
        Assert.Equal(1, middle.Total.Calls);
        Assert.Equal((0L, 0.0), (none.Total.Calls, none.Total.CostUsd));
        Assert.Empty(none.Groups);
    }

    [Fact]
    public void What_was_spent_stays_counted_when_the_chat_is_deleted_though_its_title_is_gone()
    {
        var chat = _store.Conversations.Create(spaceId: null);
        _store.Library.NameIfUnnamed(chat.Id, "Gone soon");
        Log.Record(chat.Id, null, UsagePurposes.Reply, "p:m", new ModelUsage(10, 1, 0.1));

        Assert.Equal(DeleteOutcome.Deleted, _store.Library.Delete(chat.Id));

        var (groups, total) = Log.Summarize(UsageDimensions.Chat, Today, Today);
        Assert.Equal(1, total.Calls);
        Assert.Equal((chat.Id.ToString(), null), (groups.Single().Key, groups.Single().Label));
    }

    [Fact]
    public void Something_that_calls_calls_are_not_grouped_by_is_refused()
    {
        Assert.Throws<ArgumentException>(() => Log.Summarize("colour", Today, Today));
    }

    // A reply is stamped by the store, which keeps real time.
    private static DateOnly RealToday => DateOnly.FromDateTime(DateTime.Now);

    private DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_time.GetUtcNow(), TimeZoneInfo.Local).DateTime);

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Local;

        public override TimeZoneInfo LocalTimeZone => Zone;

        public void Set(DateTimeOffset value) => _now = value;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
