using System.Text.Json;
using Dapper;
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

public sealed class ReviewReadingTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);

    private readonly TemporaryStore _store = new();
    private readonly TeamEditor _team;
    private readonly ChatReader _reader;
    private readonly Tool _readChats;
    private readonly Suggestions _suggestions;
    private readonly Tool _suggest;
    private readonly Guid _review;

    public ReviewReadingTests()
    {
        _team = new TeamEditor(_store.Paths, ["read_file"], TimeProvider.System, _store.Changes);
        _reader = new ChatReader(_store.Database, _store.Paths, new FixedTime(Now));
        _readChats = ReadChatsTool.Create(_reader);
        _suggestions = new Suggestions(
            _store.Database, _store.Paths, _store.Changes, _team, new KnowledgeEditor(_store.Paths, TimeProvider.System, _store.Changes), TimeProvider.System);
        _suggest = SuggestTool.Create(_suggestions, _store.Paths, _reader);
        _review = RunChat();
    }

    public void Dispose() => _store.Dispose();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private ToolContext Context(string? space = null) => new(null, Space: space, ConversationId: _review, Review: true);

    private async Task<string> ListAsync(string? space = null) =>
        (await _readChats.RunAsync(JsonElement.Parse("{}"), Context(space), Cancellation)).Text;

    private async Task<string> ReadAsync(Guid chat, string? space = null, int page = 1) =>
        (await _readChats.RunAsync(JsonElement.Parse($$"""{"chat":"{{chat}}","page":{{page}}}"""), Context(space), Cancellation)).Text;

    private Guid MakeSpace(string name)
    {
        _team.Make(editor => editor.Create(TeamKind.Space, name, new(Description: "Work.")));
        return SpaceLibrary.Scan(_store.Paths).Spaces.Single(space => space.Name == name).Id;
    }

    // A chat of the user's with what was said in it, put in the database as the service would have left it.
    private Guid Chat(
        string? title, DateTimeOffset updated, Guid? space = null, string kind = "chat", Guid? parent = null, params (string Role, string Content)[] said)
    {
        var id = Guid.CreateVersion7();
        var turn = Guid.CreateVersion7();
        using var connection = _store.Database.Open();
        connection.Execute(
            "INSERT INTO conversations (id, space_id, title, kind, parent_id, created_at, updated_at) VALUES (@id, @space, @title, @kind, @parent, @updated, @updated)",
            new { id, space, title, kind, parent, updated });
        connection.Execute("INSERT INTO turns (id, conversation_id, status, created_at) VALUES (@turn, @id, 'completed', @updated)", new { turn, id, updated });
        foreach (var (role, content) in said.Length == 0 ? [("user", "Hello"), ("assistant", "Hi.")] : said)
        {
            connection.Execute(
                "INSERT INTO messages (id, conversation_id, turn_id, role, content, created_at) VALUES (@message, @id, @turn, @role, @content, @updated)",
                new { message = Guid.CreateVersion7(), id, turn, role, content, updated });
        }

        return id;
    }

    // The chat of a run of a task, which is not one a person had.
    private Guid RunChat(string status = "running", DateTimeOffset? ended = null, Guid? task = null)
    {
        var chat = Chat("A run", Now);
        using var connection = _store.Database.Open();
        connection.Execute(
            "INSERT INTO task_runs (id, task_id, conversation_id, status, created_at, ended_at) VALUES (@run, @task, @chat, @status, @Now, @ended)",
            new { run = Guid.CreateVersion7(), task = task ?? Guid.CreateVersion7(), chat, status, Now, ended });
        return chat;
    }

    // A suggestion of a memory line, naming the chat it came from when it is made in a review.
    private static JsonElement Memory(Guid? chat) => JsonElement.Parse(
        "{\"kind\":\"memory\",\"action\":\"add\",\"target\":\"user\",\"text\":\"Prefers tea.\",\"subject\":\"Prefers tea\",\"reason\":\"Said so in two chats.\""
        + (chat is null ? "" : $",\"chat\":\"{chat}\"") + "}");

    [Fact]
    public async Task Only_the_chats_a_person_had_in_the_reviews_layer_are_listed_newest_first_with_their_titles_and_counts()
    {
        var work = MakeSpace("work");
        var older = Chat("Dinner", Now.AddDays(-2));
        var newer = Chat(null, Now.AddDays(-1), said: [("user", "a"), ("assistant", "b"), ("tool", "output"), ("assistant", ""), ("user", "c")]);
        var inSpace = Chat("Budget", Now.AddDays(-1), work);
        var handed = Chat("Handed", Now.AddDays(-1), kind: "handoff", parent: older);
        var subAgent = Chat("Sub", Now.AddDays(-1), kind: "subagent", parent: older);

        var global = await ListAsync();
        var inWork = await ListAsync("work");

        Assert.Contains($"- {newer} | 2026-12-18 | 3 messages | (no title)\n- {older} | 2026-12-17 | 2 messages | Dinner", global);
        Assert.Contains("The 2 chats changed since 2026-11-19", global);
        Assert.DoesNotContain(inSpace.ToString(), global);
        Assert.DoesNotContain("A run", global);
        Assert.DoesNotContain(handed.ToString(), global + inWork);
        Assert.DoesNotContain(subAgent.ToString(), global + inWork);
        Assert.Contains($"- {inSpace} | 2026-12-18 | 2 messages | Budget", inWork);
        Assert.DoesNotContain(older.ToString(), inWork);
    }

    [Fact]
    public async Task The_list_starts_at_the_last_review_that_completed_and_goes_back_no_more_than_thirty_days()
    {
        var task = Guid.CreateVersion7();
        var ancient = Chat("Ancient", Now.AddDays(-31));
        var before = Chat("Before", Now.AddDays(-10));
        var after = Chat("After", Now.AddDays(-3));
        var failed = RunChat("failed", Now.AddDays(-1), task);
        var thisRun = RunChat("running", null, task);
        RunChat("completed", Now.AddDays(-5), task);

        var list = (await _readChats.RunAsync(JsonElement.Parse("{}"), new ToolContext(null, ConversationId: thisRun, Review: true), Cancellation)).Text;
        var first = await ListAsync();

        Assert.Contains("changed since 2026-12-14", list);
        Assert.Contains(after.ToString(), list);
        Assert.DoesNotContain(before.ToString(), list);
        Assert.DoesNotContain(ancient.ToString(), list);
        // The run that has not been through a review before looks back thirty days, and no further.
        Assert.Contains("changed since 2026-11-19", first);
        Assert.Contains(before.ToString(), first);
        Assert.DoesNotContain(ancient.ToString(), first);
        Assert.NotEqual(failed, thisRun);
    }

    [Fact]
    public async Task No_more_than_fifty_chats_are_listed_and_an_empty_list_says_so()
    {
        Assert.StartsWith("No chat has changed since 2026-11-19.", await ListAsync());
        var ids = Enumerable.Range(0, 55).Select(number => Chat($"Chat {number}", Now.AddMinutes(-number - 1))).ToList();

        var list = await ListAsync();

        Assert.Equal(50, list.Split('\n').Count(line => line.StartsWith("- ", StringComparison.Ordinal)));
        Assert.Contains(ids[0].ToString(), list);
        Assert.DoesNotContain(ids[54].ToString(), list);
    }

    [Fact]
    public async Task A_chat_is_read_without_what_tools_returned_a_page_at_a_time()
    {
        var long1 = new string('q', 15_000);
        var long2 = new string('z', 25_000);
        var chat = Chat("Long", Now.AddDays(-1), said: [("user", "Stop using bullet points."), ("assistant", long1), ("tool", "SECRET tool output"), ("user", long2)]);

        var first = await ReadAsync(chat);
        var second = await ReadAsync(chat, page: 2);
        var beyond = await ReadAsync(chat, page: 9);

        Assert.StartsWith("The chat Long, last changed 2026-12-18, page 1 of 3.", first);
        Assert.Contains("User: Stop using bullet points.\n\nEnkidu: qqqq", first);
        Assert.Contains("page 2 of 3", second);
        Assert.Contains("page 3 of 3", beyond);
        Assert.DoesNotContain("SECRET", first + second + beyond);
        Assert.Equal(long1.Length + long2.Length, (first + second + beyond).Count(letter => letter is 'q' or 'z'));
        Assert.True(first.Length < ChatReader.PageLength + 300);
    }

    [Fact]
    public async Task A_chat_that_is_not_the_reviews_to_read_is_refused_as_if_it_were_not_there()
    {
        var work = MakeSpace("work");
        var inSpace = Chat("Budget", Now, work);
        var global = Chat("Dinner", Now);
        var run = RunChat();
        var handed = Chat("Handed", Now, kind: "handoff", parent: global);

        foreach (var chat in new[] { inSpace, run, handed, Guid.CreateVersion7() })
        {
            var refused = await Assert.ThrowsAsync<ToolException>(() => ReadAsync(chat));
            Assert.Equal("There is no such chat that you may read. Use the ids from the list.", refused.Message);
        }

        await Assert.ThrowsAsync<ToolException>(() => ReadAsync(global, "work"));
        await Assert.ThrowsAsync<ToolException>(() => _readChats.RunAsync(JsonElement.Parse("""{"chat":"not an id"}"""), Context(), Cancellation));
        Assert.Contains("Budget", await ReadAsync(inSpace, "work"));
    }

    [Fact]
    public async Task A_suggestion_in_a_review_names_a_chat_it_may_read_and_is_credited_to_it()
    {
        var read = Chat("Dinner", Now.AddDays(-1));
        var work = MakeSpace("work");
        var elsewhere = Chat("Budget", Now, work);
        var missing = await Assert.ThrowsAsync<ToolException>(() => _suggest.RunAsync(Memory(null), Context(), Cancellation));
        var other = await Assert.ThrowsAsync<ToolException>(() => _suggest.RunAsync(Memory(elsewhere), Context(), Cancellation));
        var made = await _suggest.RunAsync(Memory(read), Context(), Cancellation);

        Assert.Contains("chat must be the id of a chat you may read", missing.Message);
        Assert.Contains("chat must be the id of a chat you may read", other.Message);
        Assert.Contains("1 now wait in the list.", made.Text);
        Assert.Equal(read, Assert.Single(_suggestions.List("waiting", null)).ConversationId);
    }

    [Fact]
    public async Task A_chat_with_a_person_cannot_name_a_chat_and_is_not_told_how_many_wait()
    {
        var chat = Chat("Dinner", Now);
        var refused = await Assert.ThrowsAsync<ToolException>(() => _suggest.RunAsync(Memory(chat), new ToolContext(null, ConversationId: _review), Cancellation));
        var made = await _suggest.RunAsync(Memory(null), new ToolContext(null, ConversationId: chat), Cancellation);

        Assert.Equal("chat is only for a review of earlier chats.", refused.Message);
        Assert.DoesNotContain("now wait", made.Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_review_has_three_of_its_tools_and_nothing_else_and_only_a_review_has_read_chats(bool review)
    {
        var lead = AgentLibrary.Scan(_store.Paths).Agents[0];
        var other = new Tool(
            new ToolDefinition("custom_thing", "A tool of the user's.", JsonElement.Parse("""{"type":"object"}""")),
            (_, _) => new ToolIntent("x"),
            (_, _, _) => Task.FromResult<ToolOutput>("x"));
        _store.ScopeFor = _ => new TurnScope(review ? lead with { Tools = ["read_file", "shell", ReadChatsTool.Name] } : lead, Review: review);
        _store.CanHandOver = _ => true;
        _store.CustomTools = _ => [other];
        var model = new ListedModel(Says("Done."));
        var runner = new TurnRunner(_store.Conversations, _store.Agent(model, _suggest, _readChats, ReadKnowledgeTool.Create(_store.Paths), other), () => "test:default", _ => { }, scopes: _store.ScopeFor);
        var id = _store.Conversations.Create(spaceId: null).Id;

        var asked = _store.Conversations.PostMessage(id, "go")!.TurnId;
        runner.Wake(id);
        await _store.UntilEndOfAsync(id, asked);
        await runner.StopAsync();

        var offered = model.Requests.Single().Tools.Select(tool => tool.Name).Order().ToList();
        if (review)
        {
            Assert.Equal([ReadChatsTool.Name, ReadKnowledgeTool.Name, SuggestTool.Name], offered);
        }
        else
        {
            Assert.DoesNotContain(ReadChatsTool.Name, offered);
            Assert.Contains("custom_thing", offered);
        }
    }

    [Fact]
    public async Task A_review_may_make_more_calls_in_a_turn_than_a_chat_and_a_chat_is_stopped_at_its_limit()
    {
        var lead = AgentLibrary.Scan(_store.Paths).Agents[0];
        var calls = Enumerable.Range(0, AgentLoop.MostSteps + 5).Select(number => Calls($"call-{number}", ReadChatsTool.Name, "{}")).ToList();
        var outcomes = new List<string?>();
        foreach (var review in new[] { true, false })
        {
            _store.ScopeFor = _ => new TurnScope(lead, Review: review);
            var model = new ListedModel([.. calls.Select(call => new[] { call, new ReplyEnd("tool_calls", null) }), Says("Done.")]);
            var runner = new TurnRunner(_store.Conversations, _store.Agent(model, _readChats), () => "test:default", _ => { }, scopes: _store.ScopeFor);
            var id = _store.Conversations.Create(spaceId: null).Id;

            var asked = _store.Conversations.PostMessage(id, "go")!.TurnId;
            runner.Wake(id);
            var seen = await _store.UntilEndOfAsync(id, asked);
            await runner.StopAsync();

            outcomes.Add(TemporaryStore.Data<TurnCompletedData>(seen[^1]).Error?.Code);
        }

        Assert.Equal([null, TurnErrorCodes.StepLimit], outcomes);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
