using System.Net;
using System.Net.Http.Json;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class PermissionApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();

    private readonly ListedModel _model = new(
        [ListedModel.Calls("1", "load_skill", """{"name":"notes"}"""), new ReplyEnd("tool_calls", null)],
        ListedModel.Says("done"),
        [ListedModel.Calls("2", "load_skill", """{"name":"notes"}"""), new ReplyEnd("tool_calls", null)],
        ListedModel.Says("done"));

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync()
    {
        await _host.StartAsync(_model);
        Write(Path.Combine(_host.Paths.SkillsDirectory, "notes", "SKILL.md"), "---\nname: notes\ndescription: Notes.\n---\nWrite it down.");
        Write(Path.Combine(_host.Paths.SpacesDirectory, "work", "SPACE.md"), "---\nname: work\ndescription: Test space.\n---\n");
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task A_rule_set_decides_the_next_tool_call_and_taken_out_leaves_it_as_before()
    {
        var chat = await _host.CreateConversationAsync();
        using var stream = await _host.FollowAsync(chat);

        await PutAsync("", "load_skill", "deny");
        var refused = await CallAsync(stream, chat);
        await PutAsync("", "load_skill", null);
        var allowed = await CallAsync(stream, chat);

        Assert.True(refused.Failed);
        Assert.Contains("does not allow load_skill (policies/default.yaml)", refused.Content);
        Assert.False(allowed.Failed);
    }

    [Fact]
    public async Task The_config_and_policy_files_are_copied_as_the_service_starts_and_as_the_app_saves_them()
    {
        string Kept(string file) => Path.Combine(_host.Paths.StateDirectory, "last-good", file);
        var atStart = File.Exists(Kept("config.yaml"));

        await PutAsync("?space=work", "shell", "deny");

        Assert.True(atStart);
        Assert.Equal(File.ReadAllText(_host.Paths.SpacePolicyFile("work")), File.ReadAllText(Kept("spaces/work/policy.yaml")));
    }

    [Fact]
    public async Task Each_place_lists_every_tool_with_its_own_rule_and_the_one_everywhere()
    {
        File.WriteAllText(_host.Paths.PolicyFile, "tools:\n  shell: deny\n  brought__along: allow\n");

        var everywhere = await GetAsync("");
        var space = await PutAsync("?space=work", "web_fetch", "allow");
        var agent = await PutAsync("?agent=enkidu", "shell", "ask");

        PermissionRule Of(PermissionRules rules, string tool) => Assert.Single(rules.Items, item => item.Tool == tool);
        Assert.Equal(("deny", "deny"), (Of(everywhere, "shell").Rule, Of(everywhere, "shell").Everywhere));
        // A tool no file lists is shown as what it gets.
        Assert.Equal(("ask", "ask"), (Of(everywhere, "web_fetch").Rule, Of(everywhere, "web_fetch").Everywhere));
        Assert.Equal("allow", Of(everywhere, "delegate").Rule);
        Assert.Equal("allow", Of(everywhere, "brought__along").Rule);
        Assert.Equal(("allow", "ask"), (Of(space, "web_fetch").Rule, Of(space, "web_fetch").Everywhere));
        Assert.Null(Of(space, "shell").Rule);
        Assert.Equal("ask", Of(agent, "shell").Rule);
        Assert.Equal("tools:\n  web_fetch: allow\n", File.ReadAllText(_host.Paths.SpacePolicyFile("work")));
        Assert.Equal("tools:\n  shell: ask\n", File.ReadAllText(_host.Paths.AgentPolicyFile("enkidu")));
    }

    [Theory]
    [InlineData("", "no_such_tool", "allow", HttpStatusCode.BadRequest)]
    [InlineData("", "shell", "maybe", HttpStatusCode.BadRequest)]
    [InlineData("?space=nowhere", "shell", "allow", HttpStatusCode.NotFound)]
    [InlineData("?agent=..%2Fenkidu", "shell", "allow", HttpStatusCode.NotFound)]
    [InlineData("?space=work&agent=enkidu", "shell", "allow", HttpStatusCode.NotFound)]
    public async Task What_names_nothing_is_refused_and_nothing_is_written(string query, string tool, string rule, HttpStatusCode status)
    {
        var before = File.ReadAllText(_host.Paths.PolicyFile);

        var response = await _host.Client.PutAsJsonAsync(ApiV1.Permissions + query, new SetPermissionRequest(tool, rule), Cancellation);

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(before, File.ReadAllText(_host.Paths.PolicyFile));
        Assert.False(File.Exists(_host.Paths.SpacePolicyFile("work")));
        Assert.False(File.Exists(_host.Paths.AgentPolicyFile("enkidu")));
    }

    [Theory]
    [InlineData("tools:\n  shell: perhaps\n", "allow, ask or deny")]
    [InlineData("tools: {shell: ask}\n", "cannot change")]
    public async Task A_file_the_app_cannot_change_safely_is_left_as_it_is(string content, string said)
    {
        File.WriteAllText(_host.Paths.PolicyFile, content);

        var response = await _host.Client.PutAsJsonAsync(ApiV1.Permissions, new SetPermissionRequest("web_fetch", "allow"), Cancellation);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(said, await response.Content.ReadAsStringAsync(Cancellation));
        Assert.Equal(content, File.ReadAllText(_host.Paths.PolicyFile));
    }

    private async Task<ToolCompletedData> CallAsync(ApiTestHost.EventStream stream, Guid chat)
    {
        await _host.PostAsync(chat, "go");
        var events = await stream.UntilAsync(EventTypes.TurnCompleted);
        return ApiTestHost.Data<ToolCompletedData>(events.Single(entry => entry.Type == EventTypes.ToolCompleted));
    }

    private async Task<PermissionRules> GetAsync(string query) =>
        (await _host.Client.GetFromJsonAsync<PermissionRules>(ApiV1.Permissions + query, Cancellation))!;

    private async Task<PermissionRules> PutAsync(string query, string tool, string? rule)
    {
        var response = await _host.Client.PutAsJsonAsync(ApiV1.Permissions + query, new SetPermissionRequest(tool, rule), Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<PermissionRules>(Cancellation))!;
    }

    private static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
