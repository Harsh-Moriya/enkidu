using System.Net;
using System.Net.Http.Json;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class UsageApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();
    private readonly ScriptedModel _model = new() { Usage = new ModelUsage(1000, 100, 0.01, 400) };
    private readonly ScriptedModel _titler = new() { Usage = new ModelUsage(60, 6, 0.0002) };

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync() => await _host.StartAsync(_model, _titler);

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task Every_call_of_a_chat_is_counted_under_the_agent_that_owns_it_with_the_lead_agent_named()
    {
        var writer = await AgentAsync("writer");
        _titler.Answer("First message:\none\n\nFirst reply:\nreply one", "Chat one");
        var leadChat = await _host.CreateConversationAsync();
        await ExchangeAsync(leadChat, "one", "reply one");
        // The title's call is counted before the title is saved, so both are waited for.
        await UntilAsync(() => ReportAsync("?by=chat"), report => report.Total.Calls == 2 && report.Groups.Any(group => group.Label is not null));
        var writerChat = await CreateForAsync(writer);
        await ExchangeAsync(writerChat, "two", "reply two");

        var byAgent = await ReportAsync("?by=agent");
        var byPurpose = await ReportAsync("?by=purpose");
        var byChat = await ReportAsync("?by=chat");

        Assert.Equal(
            [("enkidu", 2L), ("writer", 1L)],
            byAgent.Groups.Select(group => (group.Label!, group.Calls)));
        Assert.Equal(writer.ToString(), byAgent.Groups.Single(group => group.Label == "writer").Key);
        Assert.Equal([("reply", 2L), ("title", 1L)], byPurpose.Groups.Select(group => (group.Key, group.Calls)));
        Assert.Equal((3L, 2060L, 206L, 800L), (byPurpose.Total.Calls, byPurpose.Total.InputTokens, byPurpose.Total.OutputTokens, byPurpose.Total.CachedTokens));
        Assert.Equal(0.0202, byPurpose.Total.CostUsd!.Value, precision: 6);
        Assert.Equal(("Chat one", leadChat.ToString()), (byChat.Groups.Single(group => group.Label is not null).Label, byChat.Groups.Single(group => group.Label is not null).Key));
    }

    [Fact]
    public async Task Calls_are_grouped_by_day_over_the_last_thirty_days_unless_a_range_is_given()
    {
        await ExchangeAsync(await _host.CreateConversationAsync(), "one", "reply one");
        var today = DateOnly.FromDateTime(DateTime.Now);

        var report = await ReportAsync("");
        var elsewhere = await ReportAsync($"?from={today.AddDays(-9):yyyy-MM-dd}&to={today.AddDays(-2):yyyy-MM-dd}");

        Assert.Equal(("day", $"{today.AddDays(-29):yyyy-MM-dd}", $"{today:yyyy-MM-dd}"), (report.By, report.From, report.To));
        Assert.Equal([($"{today:yyyy-MM-dd}", 1L)], report.Groups.Select(group => (group.Key, group.Calls)));
        Assert.Equal(0, elsewhere.Total.Calls);
        Assert.Empty(elsewhere.Groups);
    }

    [Fact]
    public async Task A_range_of_a_single_day_is_allowed()
    {
        var today = $"{DateOnly.FromDateTime(DateTime.Now):yyyy-MM-dd}";

        var report = await ReportAsync($"?from={today}&to={today}");

        Assert.Equal((today, today), (report.From, report.To));
    }

    [Fact]
    public async Task What_an_agent_that_has_since_been_removed_spent_is_still_listed_under_its_id()
    {
        var writer = await AgentAsync("writer");
        await ExchangeAsync(await CreateForAsync(writer), "one", "reply one");
        Directory.Delete(Path.Combine(_host.Paths.AgentsDirectory, "writer"), recursive: true);

        var group = Assert.Single((await ReportAsync("?by=agent")).Groups);

        Assert.Equal((writer.ToString(), null, 1L), (group.Key, group.Label, group.Calls));
    }

    [Theory]
    [InlineData("?by=colour", "by must be one of")]
    [InlineData("?from=yesterday", "from must be a day")]
    [InlineData("?to=2026-13-01", "to must be a day")]
    [InlineData("?from=2026-03-05&to=2026-03-04", "from must not be after to")]
    public async Task A_request_that_cannot_be_answered_is_refused_with_the_reason(string query, string reason)
    {
        using var response = await _host.Client.GetAsync(ApiV1.Usage + query, Cancellation);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(reason, await response.Content.ReadAsStringAsync(Cancellation));
    }

    [Fact]
    public async Task A_request_without_the_token_is_refused()
    {
        using var anonymous = new HttpClient { BaseAddress = _host.Service.Address };

        using var response = await anonymous.GetAsync(ApiV1.Usage, Cancellation);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private async Task<Guid> AgentAsync(string name)
    {
        var directory = Path.Combine(_host.Paths.AgentsDirectory, name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "AGENT.md"), $"---\nname: {name}\ndescription: Test agent.\n---\nWork.");
        var list = await _host.Client.GetFromJsonAsync<AgentList>(ApiV1.Agents, Cancellation);
        return list!.Items.Single(agent => agent.Name == name).Id;
    }

    private async Task<Guid> CreateForAsync(Guid agent)
    {
        using var response = await _host.Client.PostAsJsonAsync(
            ApiV1.Conversations, new CreateConversationRequest(SpaceId: null, AgentId: agent), Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Conversation>(Cancellation))!.Id;
    }

    private async Task ExchangeAsync(Guid chat, string said, string reply)
    {
        _model.Answer(said, reply);
        using var stream = await _host.FollowAsync(chat);
        await _host.PostAsync(chat, said);
        await stream.UntilAsync(EventTypes.TurnCompleted);
    }

    private async Task<UsageReport> ReportAsync(string query)
    {
        using var response = await _host.Client.GetAsync(ApiV1.Usage + query, Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<UsageReport>(Cancellation))!;
    }

    private static async Task UntilAsync(Func<Task<UsageReport>> read, Func<UsageReport, bool> done)
    {
        for (var attempt = 0; attempt < 100 && !done(await read()); attempt++)
        {
            await Task.Delay(50, Cancellation);
        }
    }
}
