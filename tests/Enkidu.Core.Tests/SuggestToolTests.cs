using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Agents;
using Enkidu.Core.Conversations;
using Enkidu.Core.Knowledge;
using Enkidu.Core.Learning;
using Enkidu.Core.Models;
using Enkidu.Core.Spaces;
using Enkidu.Core.Team;
using Enkidu.Core.Tools;
using static Enkidu.Core.Tests.ListedModel;

namespace Enkidu.Core.Tests;

public sealed class SuggestToolTests : IDisposable
{
    private readonly TemporaryStore _store = new();
    private readonly TeamEditor _team;
    private readonly Suggestions _suggestions;
    private readonly Tool _tool;

    public SuggestToolTests()
    {
        _team = new TeamEditor(_store.Paths, ["read_file"], TimeProvider.System, _store.Changes);
        _suggestions = new Suggestions(
            _store.Database, _store.Paths, _store.Changes, _team, new KnowledgeEditor(_store.Paths, TimeProvider.System, _store.Changes), TimeProvider.System);
        _tool = SuggestTool.Create(_suggestions, _store.Paths, new ChatReader(_store.Database, _store.Paths, TimeProvider.System));
    }

    public void Dispose() => _store.Dispose();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private Task<ToolOutput> RunAsync(string arguments, ToolContext? context = null) =>
        _tool.RunAsync(JsonElement.Parse(arguments), context ?? new ToolContext(null), Cancellation);

    private void MakeSpace(string name = "work") => _team.Make(editor => editor.Create(TeamKind.Space, name, new(Description: "Work.")));

    private Guid Waiting(string text, string subject) =>
        _suggestions.Add(new("memory", "add", "user", Text: text), subject, "Said so.", null, default).Id;

    private static string Memory(string text, string extra = "") =>
        $$"""{"kind":"memory","action":"add","target":"user","text":"{{text}}","subject":"{{text}}","reason":"Said so."{{extra}}}""";

    [Fact]
    public async Task What_waits_or_was_turned_down_about_the_same_place_is_shown_and_nothing_is_added_the_first_time()
    {
        var waiting = Waiting("Lives in Mumbai.", "City");
        _suggestions.Reject(Waiting("Likes tabs.", "Tabs"), "Not true");
        var announced = new List<string>();

        var said = await RunAsync(Memory("Lives in Pune."), new ToolContext(null, Suggested: (_, subject) => announced.Add(subject)));

        Assert.StartsWith("Nothing was added", said.Text);
        Assert.Contains("not facts about the user", said.Text);
        Assert.Contains($"- {waiting}, waiting, \"City\": Lives in Mumbai.", said.Text);
        Assert.Contains("- turned down, \"Tabs\": Likes tabs. The user said: Not true", said.Text);
        Assert.Equal(waiting, Assert.Single(_suggestions.List("waiting", null)).Id);
        Assert.Empty(announced);
    }

    [Theory]
    [InlineData(",\"new\":true")]
    // Some models send a boolean as text.
    [InlineData(",\"new\":\"true\"")]
    public async Task Said_to_be_new_it_waits_beside_the_others(string extra)
    {
        Waiting("Lives in Mumbai.", "City");

        var said = await RunAsync(Memory("Prefers tea.", extra));

        Assert.StartsWith("Suggested: Prefers tea.", said.Text);
        Assert.Equal(2, _suggestions.List("waiting", null).Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData(",\"new\":true")]
    public async Task A_change_that_already_waits_is_refused_whatever_is_said(string extra)
    {
        Waiting("Lives in Mumbai.", "City");

        var refused = await Assert.ThrowsAsync<ToolException>(() => RunAsync(Memory("lives in  MUMBAI.", extra)));

        Assert.Equal("That is already suggested, or was rejected.", refused.Message);
        Assert.Single(_suggestions.List("waiting", null));
    }

    [Theory]
    [InlineData("""{"kind":"memory","action":"add","target":"agent","text":"Short first.","subject":"s","reason":"r"}""")]
    [InlineData("""{"kind":"knowledge","action":"add","target":"about/city","text":"Pune.","description":"Where.","subject":"s","reason":"r"}""")]
    public async Task What_waits_about_another_place_does_not_hold_a_suggestion_back(string arguments)
    {
        Waiting("Lives in Mumbai.", "City");

        await RunAsync(arguments);

        Assert.Equal(2, _suggestions.List("waiting", null).Count);
    }

    [Fact]
    public async Task A_waiting_one_that_is_named_is_rewritten_and_keeps_its_id_and_the_old_diff_no_longer_approves_it()
    {
        var id = Waiting("Lives in Mumbai.", "City");
        var seen = _suggestions.Find(id)!.Shown!;
        var chat = _store.Conversations.Create(spaceId: null).Id;
        var announced = new List<Guid>();

        var said = await RunAsync(
            Memory("Lives in Pune.", $",\"replaces\":\"{id}\""),
            new ToolContext(null, ConversationId: chat, Suggested: (added, _) => announced.Add(added)));

        var one = Assert.Single(_suggestions.List("waiting", null));
        Assert.StartsWith("Rewrote the waiting suggestion: Lives in Pune.", said.Text);
        Assert.Equal((id, "Lives in Pune.", "Lives in Pune.", chat), (one.Id, one.Subject, one.Text, one.ConversationId));
        Assert.Equal([id], announced);
        Assert.Equal(ErrorCodes.SuggestionChanged, Assert.Throws<TeamException>(() => _suggestions.Approve(id, seen)).Code);
    }

    // The line that waits is in no file yet, so a model that says it replaces or updates it has nothing to point at.
    [Theory]
    [InlineData("""{"kind":"memory","action":"replace","target":"user","text":"Lives in Pune."}""")]
    [InlineData("""{"kind":"memory","action":"replace","target":"user","match":"Mumbai","text":"Lives in Pune."}""")]
    public async Task A_replacement_of_a_line_that_only_waits_is_still_an_addition(string call)
    {
        var id = Waiting("Lives in Mumbai.", "City");

        await RunAsync(call[..^1] + $",\"subject\":\"City\",\"reason\":\"Moved.\",\"replaces\":\"{id}\"}}");

        var one = Assert.Single(_suggestions.List("waiting", null));
        Assert.Equal((id, "add", "Lives in Pune.", null), (one.Id, one.Action, one.Text, one.Match));
    }

    [Fact]
    public async Task An_update_of_a_document_that_only_waits_adds_it_with_what_the_update_leaves_unsaid()
    {
        var id = _suggestions.Add(new("knowledge", "add", "about/city", Text: "Mumbai.", Description: "Where."), "City", "r", null, default).Id;

        await RunAsync($$"""{"kind":"knowledge","action":"update","target":"about/city","text":"Pune.","subject":"City","reason":"Moved.","replaces":"{{id}}"}""");

        var one = Assert.Single(_suggestions.List("waiting", null));
        Assert.Equal((id, "add", "Pune.", "Where."), (one.Id, one.Action, one.Text, one.Description));
    }

    [Fact]
    public async Task A_waiting_one_is_rewritten_when_the_list_is_full_and_when_only_its_words_about_itself_change()
    {
        var id = Waiting("Fact 0.", "Zero");
        foreach (var number in Enumerable.Range(1, Suggestions.MostWaiting - 1))
        {
            Waiting($"Fact {number}.", $"Number {number}");
        }

        await RunAsync(Memory("Fact 0.", $",\"replaces\":\"{id}\""));

        Assert.Equal("Fact 0.", _suggestions.Find(id)!.Subject);
        Assert.Equal(Suggestions.MostWaiting, _suggestions.List("waiting", null).Count);
    }

    [Theory]
    [InlineData("rejected", "Lives in Delhi.", "replaces must be")]
    [InlineData("elsewhere", "Lives in Delhi.", "replaces must be")]
    [InlineData("unknown", "Lives in Delhi.", "replaces must be")]
    [InlineData("no id", "Lives in Delhi.", "replaces must be")]
    // Another one says this already.
    [InlineData("waiting", "Likes tea.", "already suggested")]
    public async Task Only_a_waiting_one_about_the_same_place_is_rewritten_and_never_into_one_that_is_there(string named, string text, string why)
    {
        var waiting = Waiting("Lives in Mumbai.", "City");
        Waiting("Likes tea.", "Tea");
        var rejected = Waiting("Likes tabs.", "Tabs");
        _suggestions.Reject(rejected, null);
        var elsewhere = _suggestions.Add(new("knowledge", "add", "about/city", Text: "Pune.", Description: "Where."), "Doc", "r", null, default).Id;
        var replaces = named switch
        {
            "rejected" => rejected.ToString(),
            "elsewhere" => elsewhere.ToString(),
            "unknown" => Guid.CreateVersion7().ToString(),
            "no id" => "the city one",
            _ => waiting.ToString(),
        };
        var before = _suggestions.List("waiting", null);

        var refused = await Assert.ThrowsAsync<ToolException>(() => RunAsync(Memory(text, $",\"replaces\":\"{replaces}\"")));

        Assert.Contains(why, refused.Message);
        Assert.Equal(before.Select(one => (one.Id, one.Text)), _suggestions.List("waiting", null).Select(one => (one.Id, one.Text)));
        Assert.Equal("Likes tabs.", Assert.Single(_suggestions.List("rejected", null)).Text);
    }

    [Fact]
    public async Task One_agents_memory_is_another_place_than_the_next_ones()
    {
        _team.Make(editor => editor.Create(TeamKind.Agent, "writer", new(Description: "Writes.", Instructions: "Be brief.")));
        static string Line(string text, string extra = "") =>
            $$"""{"kind":"memory","action":"add","target":"agent","text":"{{text}}","subject":"{{text}}","reason":"r"{{extra}}}""";
        await RunAsync(Line("Short first."), new ToolContext(null, Agent: "writer"));
        var writers = Assert.Single(_suggestions.List("waiting", null)).Id;

        // The same calls from the lead agent are about its own memory.
        var refused = await Assert.ThrowsAsync<ToolException>(() => RunAsync(Line("Long first.", $",\"replaces\":\"{writers}\"")));
        var said = await RunAsync(Line("Long first."));

        Assert.Contains("replaces must be", refused.Message);
        Assert.StartsWith("Suggested: Long first.", said.Text);
        Assert.Equal(["Short first.", "Long first."], _suggestions.List("waiting", null).Select(one => one.Text));
    }

    [Fact]
    public async Task A_call_in_a_chat_waits_in_the_list_with_its_chat_without_asking_and_without_changing_anything()
    {
        var before = File.ReadAllText(_store.Paths.UserFile);
        var model = new ListedModel(
            [Calls("c1", "suggest", """{"kind":"memory","action":"add","target":"user","text":"Prefers tea.","subject":"Prefers tea","reason":"Said so twice."}"""), new ReplyEnd("tool_calls", null)],
            Says("Noted."));
        var runner = new TurnRunner(_store.Conversations, _store.Agent(model, _tool), () => "test:default", _ => { }, scopes: _store.ScopeFor);
        var id = _store.Conversations.Create(spaceId: null, workingDirectory: null, agentId: null, title: "Tea talk").Id;

        var asked = _store.Conversations.PostMessage(id, "I only drink tea")!.TurnId;
        runner.Wake(id);
        var seen = await _store.UntilEndOfAsync(id, asked);
        await runner.StopAsync();

        var created = Assert.Single(seen, entry => entry.Type == EventTypes.SuggestionCreated);
        var listed = Assert.Single(_suggestions.List("waiting", null));
        Assert.Equal((listed.Id, "Prefers tea"), (TemporaryStore.Data<SuggestionCreatedData>(created).SuggestionId, TemporaryStore.Data<SuggestionCreatedData>(created).Subject));
        Assert.Equal((id, "Said so twice."), (listed.ConversationId, listed.Reason));
        Assert.DoesNotContain(seen, entry => entry.Type == EventTypes.ApprovalRequested);
        Assert.Equal(before, File.ReadAllText(_store.Paths.UserFile));
    }

    [Fact]
    public void A_call_is_not_asked_about_by_the_tool_itself()
    {
        var intent = _tool.Examine(JsonElement.Parse("""{"kind":"memory","action":"add","subject":"Prefers tea","reason":"r"}"""), new ToolContext(null));

        Assert.False(intent.MustAsk);
        Assert.Equal("Suggest: Prefers tea", intent.Summary);
    }

    [Theory]
    [InlineData("direct", true)]
    [InlineData("with tools not listing it", true)]
    [InlineData("handed work", false)]
    [InlineData("a sub-agent", false)]
    public async Task The_tool_is_offered_only_where_a_person_answers_through_the_turn(string turn, bool offered)
    {
        var lead = AgentLibrary.Scan(_store.Paths).Agents[0];
        _store.ScopeFor = _ => turn switch
        {
            "with tools not listing it" => new TurnScope(lead with { Tools = ["read_file"] }),
            "handed work" => new TurnScope(lead, Caller: new TurnScope(lead)),
            "a sub-agent" => new TurnScope(lead, SubAgent: true),
            _ => new TurnScope(lead),
        };
        var model = new ListedModel(Says("Done."));
        var runner = new TurnRunner(_store.Conversations, _store.Agent(model, _tool), () => "test:default", _ => { }, scopes: _store.ScopeFor);
        var id = _store.Conversations.Create(spaceId: null).Id;

        var asked = _store.Conversations.PostMessage(id, "go")!.TurnId;
        runner.Wake(id);
        await _store.UntilEndOfAsync(id, asked);
        await runner.StopAsync();

        Assert.Equal(offered, model.Requests.Single().Tools.Any(tool => tool.Name == SuggestTool.Name));
    }

    [Fact]
    public async Task A_suggestion_in_a_space_chat_belongs_to_that_space_and_cannot_name_another()
    {
        MakeSpace();
        MakeSpace("home");
        var context = new ToolContext(null, Space: "work");

        await RunAsync("""{"kind":"skill","action":"create","where":"space","target":"tidy","text":"Sort.","description":"Tidy.","subject":"A skill","reason":"r"}""", context);
        await RunAsync("""{"kind":"memory","action":"add","target":"space","text":"Fridays are quiet.","subject":"A fact","reason":"r"}""", context);
        var refused = new[]
        {
            await Assert.ThrowsAsync<ToolException>(() => RunAsync("""{"kind":"space","action":"edit","target":"home","description":"x","subject":"s","reason":"r"}""", context)),
            await Assert.ThrowsAsync<ToolException>(() => RunAsync("""{"kind":"agent","action":"edit","target":"home:clerk","text":"x","subject":"s","reason":"r"}""", context)),
            await Assert.ThrowsAsync<ToolException>(() => RunAsync("""{"kind":"memory","action":"add","target":"space","text":"x","subject":"s","reason":"r"}""")),
        };

        Assert.All(_suggestions.List("waiting", null), item => Assert.Equal("work", item.Space));
        Assert.Equal(2, _suggestions.List("waiting", null).Count);
        Assert.Contains("only space it can suggest changing", refused[0].Message);
        Assert.Contains("only agents it can suggest changing", refused[1].Message);
        Assert.Contains("no space", refused[2].Message);
    }

    [Theory]
    [InlineData("none", "career/cv", false)]
    [InlineData("career", "career/cv", true)]
    [InlineData("career", "health/diet", false)]
    public async Task An_agent_suggests_only_the_knowledge_it_could_write(string allowed, string path, bool made)
    {
        IReadOnlyList<string> folders = allowed == "none" ? [] : [allowed];
        var arguments = $$"""{"kind":"knowledge","action":"add","target":"{{path}}","description":"Holds it.","text":"Text.","subject":"A document","reason":"r"}""";

        if (made)
        {
            await RunAsync(arguments, new ToolContext(null, Knowledge: folders));
            Assert.Single(_suggestions.List("waiting", null));
        }
        else
        {
            await Assert.ThrowsAsync<ToolException>(() => RunAsync(arguments, new ToolContext(null, Knowledge: folders)));
            Assert.Empty(_suggestions.List("waiting", null));
        }
    }

    [Fact]
    public async Task An_agent_suggests_a_change_to_itself_or_to_another_by_name_and_only_text_can_be_asked_for()
    {
        _team.Make(editor => editor.Create(TeamKind.Agent, "writer", new(Description: "Writes.", Instructions: "Be brief.", Tools: ["read_file"])));

        await RunAsync("""{"kind":"agent","action":"edit","text":"Be brief and kind.","subject":"Kinder","reason":"r"}""", new ToolContext(null, Agent: "writer"));
        await RunAsync("""{"kind":"memory","action":"add","target":"agent","text":"Short first.","subject":"Short","reason":"r"}""", new ToolContext(null, Agent: "writer"));
        // A model, tools or delegation are not in what a call can carry, and are not read if sent.
        await RunAsync("""{"kind":"agent","action":"edit","target":"writer","description":"Writes well.","model":"x:y","tools":["shell"],"subject":"Better","reason":"r","new":true}""");
        foreach (var item in _suggestions.List("waiting", null))
        {
            _suggestions.Approve(item.Id, item.Shown!);
        }

        var file = File.ReadAllText(Path.Combine(_store.Paths.Home, "agents/writer/AGENT.md"));
        Assert.Contains("Be brief and kind.", file);
        Assert.Contains("Writes well.", file);
        Assert.DoesNotContain("shell", file.Replace("read_file", ""));
        Assert.DoesNotContain("x:y", file);
        Assert.Contains("- Short first.", File.ReadAllText(Path.Combine(_store.Paths.Home, "agents/writer/MEMORY.md")));
        Assert.False(File.Exists(Path.Combine(_store.Paths.Home, "agents/enkidu/MEMORY.md")));
    }

    [Theory]
    [InlineData("""{"kind":"tools","action":"add","subject":"s","reason":"r"}""", "kind must be")]
    [InlineData("""{"kind":"memory","action":"add","target":"nobody","text":"x","subject":"s","reason":"r"}""", "target must be")]
    [InlineData("""{"kind":"knowledge","action":"add","where":"space","target":"a/b","text":"x","description":"d","subject":"s","reason":"r"}""", "no space")]
    [InlineData("""{"kind":"memory","action":"add","target":"user","text":"x","subject":"","reason":"r"}""", "subject")]
    [InlineData("""{"kind":"memory","action":"add","target":"user","text":"x","subject":"s"}""", "reason is required")]
    public async Task What_cannot_be_suggested_says_why_to_the_model(string arguments, string reason)
    {
        var refused = await Assert.ThrowsAsync<ToolException>(() => RunAsync(arguments));

        Assert.Contains(reason, refused.Message);
        Assert.Empty(_suggestions.List("waiting", null));
    }
}
