using System.Globalization;
using Dapper;
using Microsoft.Data.Sqlite;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Storage;

namespace Enkidu.Core.Conversations;

/// <summary>What the model calls cost: a row for each, and the rows added up.</summary>
public sealed class UsageLog(Database database, TimeProvider time)
{
    // A reply is written in the same transaction as the message, so this is also run by the conversation store. The
    // model is the turn's when none is given.
    internal const string InsertSql =
        $"""
        INSERT INTO usage (id, conversation_id, turn_id, agent_id, purpose, model, input_tokens, output_tokens, cached_tokens, cost_usd, list_cost_usd, run_id, created_at)
        VALUES (
          @Id, @ConversationId, @TurnId, (SELECT agent_id FROM conversations WHERE id = @ConversationId), @Purpose,
          COALESCE(@Model, (SELECT model FROM turns WHERE id = @TurnId), ''), @InputTokens, @OutputTokens, @CachedTokens, @CostUsd, @ListCostUsd,
          ({RunOfChatSql}), @Now)
        """;

    /// <summary>
    /// The run whose chat a chat is, or is handed work from, at any depth; null when no run is behind it. Needs
    /// <c>@ConversationId</c>.
    /// </summary>
    internal const string RunOfChatSql =
        """
        WITH RECURSIVE up(id) AS (
          SELECT @ConversationId
          UNION ALL
          SELECT c.parent_id FROM conversations c JOIN up ON c.id = up.id WHERE c.parent_id IS NOT NULL
        )
        SELECT r.id FROM task_runs r JOIN up ON r.conversation_id = up.id LIMIT 1
        """;

    /// <summary>The key, when grouping by agent, of what was spent outside a chat, which is no agent's.</summary>
    public const string OutsideChat = "outside";

    /// <summary>The part of a call's price that counts against a limit: what the provider charged, or else the list price.</summary>
    private const string Price = "COALESCE(u.cost_usd, u.list_cost_usd)";

    /// <summary>What the calls of a run cost so far. A call with no price known counts for nothing.</summary>
    public double RunSpend(Guid runId)
    {
        using var connection = database.Open();
        return connection.ExecuteScalar<double>($"SELECT COALESCE(SUM({Price}), 0) FROM usage u WHERE u.run_id = @runId", new { runId });
    }

    /// <summary>What the calls of all task runs cost on the local day that <paramref name="now"/> falls in.</summary>
    public double RunsSpendOnDayOf(DateTimeOffset now)
    {
        using var connection = OpenWithDays();
        return connection.ExecuteScalar<double>(
            $"SELECT COALESCE(SUM({Price}), 0) FROM usage u WHERE u.run_id IS NOT NULL AND {LocalDay} = @day",
            new { day = DayOf(now) });
    }

    private const string LocalDay = "local_day(u.created_at)";

    private string DayOf(DateTimeOffset at) => Day(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, time.LocalTimeZone).DateTime));

    // SQLite's own local time is the computer's, which need not be the zone that is kept.
    private SqliteConnection OpenWithDays()
    {
        var connection = database.Open();
        connection.CreateFunction("local_day", (string at) => DayOf(DateTimeOffset.Parse(at, CultureInfo.InvariantCulture)));
        return connection;
    }

    /// <param name="conversationId">Null for what was done before there was a chat to do it in.</param>
    /// <param name="model">As <c>provider:model</c>; null takes the turn's.</param>
    public void Record(Guid? conversationId, Guid? turnId, string purpose, string? model, ModelUsage usage)
    {
        using var connection = database.Open();
        connection.Execute(InsertSql, Parameters(conversationId, turnId, purpose, model, usage, time.GetUtcNow()));
    }

    internal static object Parameters(
        Guid? conversationId, Guid? turnId, string purpose, string? model, ModelUsage usage, DateTimeOffset now) => new
    {
        Id = Guid.CreateVersion7(),
        ConversationId = conversationId,
        TurnId = turnId,
        Purpose = purpose,
        Model = model,
        usage.InputTokens,
        usage.OutputTokens,
        usage.CachedTokens,
        usage.CostUsd,
        usage.ListCostUsd,
        Now = now,
    };

    /// <summary>
    /// The calls of the days from <paramref name="from"/> to <paramref name="to"/>, in the time zone that is kept, grouped by one thing.
    /// </summary>
    /// <param name="by">One of <see cref="UsageDimensions"/>.</param>
    /// <exception cref="ArgumentException"><paramref name="by"/> is not one of them.</exception>
    public (IReadOnlyList<UsageGroup> Groups, UsageGroup Total) Summarize(string by, DateOnly from, DateOnly to)
    {
        var (key, label, join) = by switch
        {
            UsageDimensions.Day => (LocalDay, "NULL", ""),
            UsageDimensions.Agent => ($"CASE WHEN u.conversation_id IS NULL THEN '{OutsideChat}' ELSE COALESCE(u.agent_id, '') END", "NULL", ""),
            UsageDimensions.Model => ("u.model", "NULL", ""),
            UsageDimensions.Chat => ("COALESCE(u.conversation_id, '')", "MAX(c.title)", "LEFT JOIN conversations c ON c.id = u.conversation_id"),
            UsageDimensions.Purpose => ("u.purpose", "NULL", ""),
            _ => throw new ArgumentException($"There is nothing to group by called {by}.", nameof(by)),
        };
        var range = new { From = Day(from), To = Day(to) };
        var order = by == UsageDimensions.Day ? "1" : "SUM(u.input_tokens + u.output_tokens) DESC, 1";
        using var connection = OpenWithDays();
        var groups = connection
            .Query<Row>($"{Select(key, label)} {join} WHERE {LocalDay} BETWEEN @From AND @To GROUP BY 1 ORDER BY {order}", range)
            .Select(row => row.ToGroup(by))
            .ToList();
        var total = connection.QuerySingle<Row>($"{Select("'total'", "NULL")} WHERE {LocalDay} BETWEEN @From AND @To", range);
        return (groups, total.ToGroup(null));
    }

    /// <summary>A day as the API writes it, <c>yyyy-MM-dd</c>.</summary>
    public static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Select(string key, string label) =>
        $"""
        SELECT {key} AS Key, {label} AS Label, COUNT(*) AS Calls, COALESCE(SUM(u.input_tokens), 0) AS InputTokens,
          COALESCE(SUM(u.output_tokens), 0) AS OutputTokens, COALESCE(SUM(u.cached_tokens), 0) AS CachedTokens,
          SUM(u.cost_usd) AS CostUsd, COALESCE(SUM(u.cost_usd IS NULL), 0) AS UnpricedCalls
        FROM usage u
        """;

    // Dapper fills these by name, and a record's constructor would have to match the types the database reports.
    private sealed class Row
    {
        public string Key { get; set; } = "";

        public string? Label { get; set; }

        public long Calls { get; set; }

        public long InputTokens { get; set; }

        public long OutputTokens { get; set; }

        public long CachedTokens { get; set; }

        public double? CostUsd { get; set; }

        public long UnpricedCalls { get; set; }

        // The sum is of the calls that have a price; how many have none goes beside it, and with none priced there is no sum.
        public UsageGroup ToGroup(string? by) => new(
            by is UsageDimensions.Agent or UsageDimensions.Chat && Guid.TryParse(Key, out var id) ? id.ToString() : Key,
            Label,
            Calls,
            InputTokens,
            OutputTokens,
            CachedTokens,
            CostUsd ?? (UnpricedCalls > 0 ? null : 0),
            UnpricedCalls);
    }
}
