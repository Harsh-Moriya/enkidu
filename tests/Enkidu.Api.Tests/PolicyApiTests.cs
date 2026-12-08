using System.Net.Http.Json;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class PolicyApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();

    // The lead agent has load_skill in every chat, and the global file of a new home allows it.
    private readonly ListedModel _model = new(
        [ListedModel.Calls("1", "load_skill", """{"name":"notes"}"""), new ReplyEnd("tool_calls", null)],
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
    public async Task A_space_that_denies_a_tool_refuses_it_in_its_chats_and_names_the_file()
    {
        Write(_host.Paths.SpacePolicyFile("work"), "tools:\n  load_skill: deny\n");
        var chat = await CreateAsync();

        using var stream = await _host.FollowAsync(chat);
        await _host.PostAsync(chat, "go");
        var events = await stream.UntilAsync(EventTypes.TurnCompleted);

        var result = ApiTestHost.Data<ToolCompletedData>(events.Single(entry => entry.Type == EventTypes.ToolCompleted));
        Assert.True(result.Failed);
        Assert.Contains("does not allow load_skill (spaces/work/policy.yaml)", result.Content);
    }

    [Fact]
    public async Task A_chat_whose_space_can_no_longer_be_read_asks_before_a_tool_that_was_allowed()
    {
        var chat = await CreateAsync();
        Write(Path.Combine(_host.Paths.SpacesDirectory, "work", "SPACE.md"), "a typo took the front matter");

        using var stream = await _host.FollowAsync(chat);
        await _host.PostAsync(chat, "go");
        var events = await stream.UntilAsync(EventTypes.ApprovalRequested);

        Assert.Equal("load_skill", ApiTestHost.Data<ApprovalRequestedData>(events[^1]).Tool);
    }

    private async Task<Guid> CreateAsync()
    {
        var space = (await _host.Client.GetFromJsonAsync<SpaceList>(ApiV1.Spaces, Cancellation))!.Items.Single().Id;
        using var response = await _host.Client.PostAsJsonAsync(ApiV1.Conversations, new CreateConversationRequest(space), Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Conversation>(Cancellation))!.Id;
    }

    private static void Write(string file, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }
}
