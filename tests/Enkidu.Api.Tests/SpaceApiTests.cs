using System.Net;
using System.Net.Http.Json;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class SpaceApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();
    private readonly ScriptedModel _model = new() { Usage = new ModelUsage(10, 1, 0.001) };

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync() => await _host.StartAsync(_model);

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task Spaces_are_listed_by_name_with_what_cannot_be_used_or_followed()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_host.Paths.Home, "billing")).FullName;
        Space("work", $"lead: reviewer\nworking_folder: {folder}\n");
        Space("garden", "lead: gardener\nworking_folder: " + Path.Combine(_host.Paths.Home, "gone") + "\n");
        Space("broken", "", description: "");
        Agent("work", "reviewer");

        var list = await GetAsync<SpaceList>(ApiV1.Spaces);

        Assert.Equal(["garden", "work"], list.Items.Select(space => space.Name));
        var work = list.Items[1];
        Assert.Equal(("Test space.", "reviewer", folder), (work.Description, work.Lead, work.WorkingDirectory));
        Assert.Equal(["broken", "garden", "garden"], list.Problems.Select(problem => problem.Folder));
        Assert.Contains("no description", list.Problems[0].Reason);
        Assert.Contains("gardener is not an agent", list.Problems[1].Reason);
        Assert.Contains("is not a folder", list.Problems[2].Reason);
    }

    [Fact]
    public async Task A_chat_in_a_space_starts_with_its_lead_agent_in_its_folder_unless_told_otherwise()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_host.Paths.Home, "billing")).FullName;
        var elsewhere = Directory.CreateDirectory(Path.Combine(_host.Paths.Home, "elsewhere")).FullName;
        Space("work", $"lead: reviewer\nworking_folder: {folder}\n");
        Agent("work", "reviewer");
        var space = (await GetAsync<SpaceList>(ApiV1.Spaces)).Items.Single();
        var agents = await GetAsync<AgentList>($"{ApiV1.Agents}?spaceId={space.Id}");
        var reviewer = agents.Items.Single(agent => agent.Name == "reviewer").Id;
        var lead = agents.Items.Single(agent => agent.Orchestrator).Id;

        var plain = await CreateAsync(new CreateConversationRequest(space.Id));
        var told = await CreateAsync(new CreateConversationRequest(space.Id, elsewhere, lead));
        var outside = await CreateAsync(new CreateConversationRequest(SpaceId: null));
        foreach (var chat in new[] { plain, outside })
        {
            using var posted = await _host.Client.PostAsJsonAsync(ApiV1.Messages(chat.Id), new PostMessageRequest("hello"), Cancellation);
            posted.EnsureSuccessStatusCode();
        }

        var detail = await GetAsync<ConversationDetail>(ApiV1.Conversation(plain.Id));
        // The chats of a space are those with a message there, searched or not.
        foreach (var address in new[] { $"{ApiV1.Conversations}?spaceId={space.Id}", $"{ApiV1.Conversations}?spaceId={space.Id}&query=hello" })
        {
            Assert.Equal([plain.Id], (await GetAsync<ConversationList>(address)).Items.Select(chat => chat.Id));
        }

        Assert.Equal((space.Id, folder, reviewer), (plain.SpaceId, plain.WorkingDirectory, plain.AgentId));
        Assert.Equal((space.Id, elsewhere, null), (told.SpaceId, told.WorkingDirectory, told.AgentId));
        Assert.Equal(space.Id, detail.Summary.SpaceId);
    }

    [Fact]
    public async Task A_lead_that_names_no_agent_leaves_the_chat_to_the_lead_agent()
    {
        Space("garden", "lead: gardener\n");
        var garden = (await GetAsync<SpaceList>(ApiV1.Spaces)).Items.Single().Id;

        var chat = await CreateAsync(new CreateConversationRequest(garden, _host.Paths.Home));

        Assert.Null(chat.AgentId);
    }

    [Fact]
    public async Task A_chat_is_refused_when_the_space_or_its_folder_or_the_agent_does_not_fit()
    {
        Space("work", "working_folder: " + Path.Combine(_host.Paths.Home, "gone") + "\n");
        Space("home", "");
        Agent("work", "reviewer");
        var spaces = (await GetAsync<SpaceList>(ApiV1.Spaces)).Items;
        var work = spaces.Single(space => space.Name == "work").Id;
        var home = spaces.Single(space => space.Name == "home").Id;
        var reviewer = (await GetAsync<AgentList>(ApiV1.Agents)).Items.Single(agent => agent.Name == "work:reviewer").Id;

        await RefusedAsync(new CreateConversationRequest(Guid.CreateVersion7()), "not the id of a space");
        await RefusedAsync(new CreateConversationRequest(work), "is not a folder on this computer");
        await RefusedAsync(new CreateConversationRequest(SpaceId: null, AgentId: reviewer), "belongs to the space work");
        await RefusedAsync(new CreateConversationRequest(home, AgentId: reviewer), "belongs to the space work");
    }

    [Fact]
    public async Task Agents_and_skills_are_listed_as_they_are_inside_a_space_and_outside_it()
    {
        Space("work", "");
        Agent("work", "reviewer");
        Space("home", "");
        Agent("home", "cook");
        Skill(space: null, "notes");
        Skill("work", "oncall");
        var work = (await GetAsync<SpaceList>(ApiV1.Spaces)).Items.Single(space => space.Name == "work").Id;

        var outsideAgents = await GetAsync<AgentList>(ApiV1.Agents);
        var insideAgents = await GetAsync<AgentList>($"{ApiV1.Agents}?spaceId={work}");
        var outsideSkills = await GetAsync<SkillList>(ApiV1.Skills);
        var insideSkills = await GetAsync<SkillList>($"{ApiV1.Skills}?spaceId={work}");

        Assert.Equal([("enkidu", null), ("home:cook", "home"), ("work:reviewer", "work")], outsideAgents.Items.Select(agent => (agent.Name, agent.Space)));
        Assert.Equal([("enkidu", null), ("reviewer", "work")], insideAgents.Items.Select(agent => (agent.Name, agent.Space)));
        Assert.Equal([("notes", null)], outsideSkills.Items.Select(skill => (skill.Name, skill.Space)));
        Assert.Equal([("notes", null), ("oncall", "work")], insideSkills.Items.Select(skill => (skill.Name, skill.Space)));
        foreach (var address in new[] { ApiV1.Agents, ApiV1.Skills })
        {
            using var response = await _host.Client.GetAsync($"{address}?spaceId={Guid.CreateVersion7()}", Cancellation);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [Fact]
    public async Task A_reply_in_a_space_is_made_with_the_spaces_instructions_and_counted_under_its_agent()
    {
        Space("work", "lead: reviewer\n", body: "Run the tests first.");
        Agent("work", "reviewer");
        var work = (await GetAsync<SpaceList>(ApiV1.Spaces)).Items.Single().Id;
        var chat = await CreateAsync(new CreateConversationRequest(work));

        _model.Answer("hello", "hi");
        using var stream = await _host.FollowAsync(chat.Id);
        await _host.PostAsync(chat.Id, "hello");
        await stream.UntilAsync(EventTypes.TurnCompleted);
        var usage = await GetAsync<UsageReport>($"{ApiV1.Usage}?by=agent");

        var prompt = _model.Requests.First().SystemPrompt;
        Assert.Contains("Run the tests first.", prompt);
        Assert.Contains("# Your role as reviewer", prompt);
        Assert.Equal("work:reviewer", Assert.Single(usage.Groups).Label);
    }

    private void Space(string name, string front, string description = "Test space.", string body = "")
    {
        var directory = Path.Combine(_host.Paths.SpacesDirectory, name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "SPACE.md"), $"---\nname: {name}\ndescription: {description}\n{front}---\n{body}");
    }

    private void Agent(string space, string name)
    {
        var directory = Path.Combine(_host.Paths.AgentsDirectoryOf(space), name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "AGENT.md"), $"---\nname: {name}\ndescription: Test agent.\n---\nWork.");
    }

    private void Skill(string? space, string name)
    {
        var directory = Path.Combine(_host.Paths.SkillsDirectoryOf(space), name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "SKILL.md"), $"---\nname: {name}\ndescription: Test skill.\n---\nDo it.");
    }

    private async Task<T> GetAsync<T>(string address)
    {
        using var response = await _host.Client.GetAsync(address, Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>(Cancellation))!;
    }

    private async Task<Conversation> CreateAsync(CreateConversationRequest request)
    {
        using var response = await _host.Client.PostAsJsonAsync(ApiV1.Conversations, request, Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Conversation>(Cancellation))!;
    }

    private async Task RefusedAsync(CreateConversationRequest request, string reason)
    {
        using var response = await _host.Client.PostAsJsonAsync(ApiV1.Conversations, request, Cancellation);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(reason, await response.Content.ReadAsStringAsync(Cancellation));
    }
}
