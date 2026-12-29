using System.Runtime.CompilerServices;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Agents;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;
using Enkidu.Core.Spaces;
using Enkidu.Core.Tools;
using static Enkidu.Core.Tests.ListedModel;

namespace Enkidu.Core.Tests;

public sealed class HandOffTests : IAsyncLifetime
{
    private readonly TemporaryStore _store = new();
    private TurnRunner? _runner;

    public HandOffTests()
    {
        _store.ScopeFor = turn => TurnScope.Of(_store.Paths, turn);
        _store.CanHandOver = scope => !HandOffTargets.Of(_store.Paths, scope).IsEmpty;
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (_runner is not null)
        {
            await _runner.StopAsync();
        }

        _store.Dispose();
    }

    private ConversationStore Conversations => _store.Conversations;

    [Fact]
    public async Task A_task_handed_to_an_agent_is_done_in_a_linked_chat_and_its_reply_returns()
    {
        Agent("writer");
        var model = new ListedModel(
            [Delegate("1", agent: "writer", task: "Write the notes."), new ReplyEnd("tool_calls", null)],
            Says("The notes are written."),
            Says("Done."));
        var runner = Runner(model);
        var id = Conversations.Create(spaceId: null, workingDirectory: _store.Paths.Home).Id;

        var events = await AnswerAsync(runner, id, "take notes");

        var started = TemporaryStore.Data<HandOffStartedData>(events.Single(entry => entry.Type == EventTypes.HandOffStarted));
        var result = Result(events);
        var child = _store.Library.Summary(started.ConversationId)!;
        Assert.Equal(("writer", null, "1"), (started.Agent, started.Space, started.CallId));
        Assert.False(result.Failed, result.Content);
        Assert.EndsWith("The notes are written.", result.Content);
        Assert.Contains(started.ConversationId.ToString(), result.Content);
        Assert.Equal((id, IdOf("writer"), _store.Paths.Home, "Write the notes"), (child.ParentId, child.AgentId, child.WorkingDirectory, child.Title));
        // The other agent is given the task and nothing of the chat that asked.
        var asked = model.Requests.ElementAt(1);
        Assert.Equal(["Write the notes."], asked.Messages.Select(message => message.Undated()));
        Assert.DoesNotContain(asked.Tools, tool => tool.Name == DelegateTool.Name);
        Assert.Contains(model.Requests.First().Tools, tool => tool.Name == DelegateTool.Name);
    }

    [Fact]
    public async Task A_task_handed_to_a_space_is_done_there_by_its_lead_in_its_folder()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_store.Paths.Home, "billing-code")).FullName;
        Space("billing", $"lead: reviewer\nworking_folder: {folder}\n");
        Agent("reviewer", space: "billing");
        var model = new ListedModel(
            [Delegate("1", space: "billing", task: "Check invoice 42."), new ReplyEnd("tool_calls", null)],
            Says("It was never sent."),
            Says("Done."));
        var runner = Runner(model);
        var id = Conversations.Create(spaceId: null).Id;

        var events = await AnswerAsync(runner, id, "what about invoice 42?");

        var started = TemporaryStore.Data<HandOffStartedData>(events.Single(entry => entry.Type == EventTypes.HandOffStarted));
        var child = _store.Library.Summary(started.ConversationId)!;
        var space = Assert.Single(SpaceLibrary.Scan(_store.Paths).Spaces);
        Assert.Equal(("reviewer", "billing"), (started.Agent, started.Space));
        Assert.Equal((space.Id, folder), (child.SpaceId, child.WorkingDirectory));
        Assert.StartsWith("reviewer in the space billing finished the task, in chat ", Result(events).Content);
    }

    [Fact]
    public async Task A_space_that_names_no_lead_is_worked_in_by_the_lead_agent()
    {
        Space("billing", "");
        var runner = Runner(new ListedModel([Delegate("1", space: "billing", task: "x"), new ReplyEnd("tool_calls", null)], Says("ok"), Says("Done.")));
        var id = Conversations.Create(spaceId: null).Id;

        var events = await AnswerAsync(runner, id, "go");

        var started = TemporaryStore.Data<HandOffStartedData>(events.Single(entry => entry.Type == EventTypes.HandOffStarted));
        Assert.Equal("enkidu", started.Agent);
        // The lead agent is recorded as any chat of its own records it.
        Assert.Null(_store.Library.Summary(started.ConversationId)!.AgentId);
    }

    [Fact]
    public async Task A_space_whose_working_folder_is_missing_is_handed_nothing()
    {
        Space("billing", $"working_folder: {Path.Combine(_store.Paths.Home, "gone")}\n");
        var runner = Runner(new ListedModel([Delegate("1", space: "billing", task: "x"), new ReplyEnd("tool_calls", null)], Says("Done.")));
        var id = Conversations.Create(spaceId: null).Id;

        var result = Result(await AnswerAsync(runner, id, "go"));

        Assert.True(result.Failed);
        Assert.Contains("is not a folder on this computer", result.Content);
        Assert.Single(_store.Library.List(ArchiveFilters.All, null, 10));
    }

    [Theory]
    [InlineData("enkidu", null, "reviewer", "billing", "reviewer in billing")]
    [InlineData("enkidu", null, "enkidu", "billing", "enkidu in billing")]
    [InlineData("enkidu", null, "writer", "billing", "writer in billing")]
    [InlineData("planner", null, "researcher", "billing", "researcher in billing")]
    [InlineData("planner", null, "reviewer", "billing", "reviewer in billing")]
    [InlineData("planner", null, "enkidu", "billing", "enkidu in billing")]
    [InlineData("planner", null, "writer", "billing", "The space billing has no agent named writer that you can hand to.")]
    [InlineData("planner", null, "writer", null, "You cannot hand work to an agent named writer. You can hand to agents: researcher; spaces: billing.")]
    [InlineData("enkidu", "billing", "writer", null, "writer in billing")]
    [InlineData("enkidu", "billing", "writer", "billing", "writer in billing")]
    [InlineData("enkidu", "billing", "writer", "home", "You cannot hand work to the space home.")]
    [InlineData("writer", null, "researcher", null, "You cannot hand work to an agent named researcher. There is nobody you can hand work to.")]
    public void An_agent_named_with_a_space_is_one_of_the_spaces_or_one_the_caller_could_reach(
        string caller, string? callerSpace, string agent, string? space, string expected)
    {
        Space("billing", "");
        Space("home", "");
        Agent("researcher");
        Agent("writer");
        Agent("planner", front: "delegates_to: [researcher]\ndelegates_to_spaces: [billing]\n");
        Agent("reviewer", space: "billing");
        var inside = SpaceLibrary.Scan(_store.Paths).Spaces.FirstOrDefault(listed => listed.Name == callerSpace);
        var self = AgentLibrary.Scan(_store.Paths, callerSpace).Agents.Single(listed => listed.Name == caller);

        string answer;
        try
        {
            var (receiver, receiverSpace) = HandOffTargets.Resolve(_store.Paths, new TurnScope(self, inside), agent, space);
            answer = $"{receiver.Name} in {receiverSpace?.Name}";
        }
        catch (ToolException refused)
        {
            answer = refused.Message;
        }

        Assert.StartsWith(expected, answer);
    }

    [Fact]
    public void The_question_about_a_hand_off_says_who_would_get_it_and_the_whole_task()
    {
        Space("billing", "");
        var lead = AgentLibrary.Scan(_store.Paths).Agents[0];
        var call = new HandOffCall(Guid.CreateVersion7(), new QueuedTurn(Guid.CreateVersion7(), null, null, null, null, null), new TurnScope(lead), "1", "test:default");
        var tool = DelegateTool.Create(_store.Paths, new HandOffs(_store.Paths, Conversations, (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask));

        var intent = tool.Examine(
            JsonElement.Parse("""{"space":"billing","task":"Check invoice 42.\nThen say why."}"""), new ToolContext(null, HandOff: call));

        Assert.Equal("Hand to enkidu in the space billing:\nCheck invoice 42.\nThen say why.", intent.Summary);
    }

    [Fact]
    public async Task Hand_offs_made_by_handed_work_count_towards_the_ten_of_the_message()
    {
        Agent("planner", front: "delegates_to: [writer]\n");
        Agent("writer");
        var replies = new List<ModelOutput[]> { new[] { Delegate("plan", agent: "planner", task: "x"), new ReplyEnd("tool_calls", null) } };
        for (var call = 1; call < HandOffs.MostPerMessage; call++)
        {
            replies.Add([Delegate($"{call}", agent: "writer", task: "x"), new ReplyEnd("tool_calls", null)]);
            replies.Add(Says("ok"));
        }

        replies.Add([Delegate("last", agent: "writer", task: "x"), new ReplyEnd("tool_calls", null)]);
        replies.Add(Says("planned"));
        replies.Add(Says("Done."));
        var runner = Runner(new ListedModel([.. replies]));
        var id = Conversations.Create(spaceId: null).Id;

        var events = await AnswerAsync(runner, id, "go");

        var planner = TemporaryStore.Data<HandOffStartedData>(events.Single(entry => entry.Type == EventTypes.HandOffStarted)).ConversationId;
        var last = _store.EventsOf(planner, EventTypes.ToolCompleted).Select(TemporaryStore.Data<ToolCompletedData>).Last();
        Assert.True(last.Failed);
        Assert.Contains("No more than 10 hand-offs", last.Content);
    }

    [Theory]
    [InlineData("enkidu", null, "researcher,writer", "billing,home")]
    [InlineData("writer", null, "", "")]
    [InlineData("planner", null, "researcher", "home")]
    [InlineData("enkidu", "billing", "planner,researcher,reviewer,writer", "")]
    public void Who_work_can_be_handed_to_is_said_by_the_agents_file_and_the_space(string agent, string? space, string agents, string spaces)
    {
        Space("billing", "");
        Space("home", "");
        Agent("researcher");
        Agent("writer");
        Agent("reviewer", space: "billing");
        if (agent == "planner" || space is not null)
        {
            Agent("planner", front: "delegates_to: [researcher, nobody]\ndelegates_to_spaces: [home]\n");
        }

        var found = SpaceLibrary.Scan(_store.Paths).Spaces.FirstOrDefault(listed => listed.Name == space);
        var self = AgentLibrary.Scan(_store.Paths, space).Agents.Single(listed => listed.Name == agent);
        var targets = HandOffTargets.Of(_store.Paths, new TurnScope(self, found));

        Assert.Equal(agents, string.Join(",", targets.Agents.Select(listed => listed.Name)));
        Assert.Equal(spaces, string.Join(",", targets.Spaces.Select(listed => listed.Name)));
    }

    [Fact]
    public void Work_can_be_handed_on_only_so_many_times()
    {
        Agent("writer");
        var lead = AgentLibrary.Scan(_store.Paths).Agents[0];
        var scope = new TurnScope(lead);
        for (var depth = 1; depth < HandOffTargets.Deepest; depth++)
        {
            scope = new TurnScope(lead, Caller: scope);
        }

        Assert.False(HandOffTargets.Of(_store.Paths, scope).IsEmpty);
        Assert.True(HandOffTargets.Of(_store.Paths, new TurnScope(lead, Caller: scope)).IsEmpty);
    }

    [Theory]
    [InlineData("""{"agent":"nobody","task":"x"}""", "cannot hand work to an agent named nobody")]
    [InlineData("""{"space":"nowhere","task":"x"}""", "cannot hand work to the space nowhere")]
    [InlineData("""{"task":"x"}""", "Name an agent or a space")]
    [InlineData("""{"agent":"writer","task":"  "}""", "task is required")]
    public async Task A_task_that_cannot_be_handed_over_makes_no_chat(string arguments, string reason)
    {
        Agent("writer");
        var model = new ListedModel([Calls("1", DelegateTool.Name, arguments), new ReplyEnd("tool_calls", null)], Says("Done."));
        var runner = Runner(model);
        var id = Conversations.Create(spaceId: null).Id;

        var result = Result(await AnswerAsync(runner, id, "go"));

        Assert.True(result.Failed);
        Assert.Contains(reason, result.Content);
        Assert.Single(_store.Library.List(ArchiveFilters.All, null, 10));
    }

    [Fact]
    public async Task One_message_leads_to_no_more_than_ten_hand_offs()
    {
        Agent("writer");
        var replies = new List<ModelOutput[]>();
        for (var call = 1; call <= HandOffs.MostPerMessage; call++)
        {
            replies.Add([Delegate($"{call}", agent: "writer", task: "x"), new ReplyEnd("tool_calls", null)]);
            replies.Add(Says("ok"));
        }

        replies.Add([Delegate("last", agent: "writer", task: "x"), new ReplyEnd("tool_calls", null)]);
        replies.Add(Says("Done."));
        var runner = Runner(new ListedModel([.. replies]));
        var id = Conversations.Create(spaceId: null).Id;

        var events = await AnswerAsync(runner, id, "go");

        var results = events.Where(entry => entry.Type == EventTypes.ToolCompleted).Select(TemporaryStore.Data<ToolCompletedData>).ToList();
        Assert.Equal(HandOffs.MostPerMessage, results.Count(result => !result.Failed));
        Assert.Contains("No more than 10 hand-offs", results[^1].Content);
    }

    [Fact]
    public async Task Handed_work_that_fails_is_told_to_the_caller_which_goes_on()
    {
        Agent("writer");
        var model = new ListedModel(
            [Delegate("1", agent: "writer", task: "x"), new ReplyEnd("tool_calls", null)],
            [new ReplyEnd("stop", null)],
            Says("Done."));
        var runner = Runner(model);
        var id = Conversations.Create(spaceId: null).Id;

        var result = Result(await AnswerAsync(runner, id, "go"));

        Assert.True(result.Failed);
        Assert.Contains("did not finish", result.Content);
        Assert.Contains("returned no text", result.Content);
    }

    [Fact]
    public async Task A_message_added_to_the_linked_chat_does_not_hold_up_the_caller()
    {
        Agent("writer");
        var model = new HeldModel(Delegate("1", agent: "writer", task: "work"));
        var runner = Runner(model);
        var id = Conversations.Create(spaceId: null).Id;
        var turn = Conversations.PostMessage(id, "go")!.TurnId;
        runner.Wake(id);
        var events = await _store.UntilAsync(id, entry => entry.Type == EventTypes.HandOffStarted);
        var child = TemporaryStore.Data<HandOffStartedData>(events[^1]).ConversationId;
        await _store.UntilAsync(child, entry => entry.Type == EventTypes.TurnStarted);

        // The user carries on in the linked chat while the handed work is still being done.
        var extra = Conversations.PostMessage(child, "extra")!.TurnId;
        runner.Wake(child);
        model.Release.SetResult();
        var ended = await _store.UntilEndOfAsync(id, turn);

        Assert.Equal(TurnStatuses.Completed, TemporaryStore.Data<TurnCompletedData>(ended[^1]).Status);
        Assert.EndsWith("The handed work is done.", Result(ended).Content);
        Assert.Null(Conversations.Outcome(child, extra).Reply);
    }

    [Fact]
    public async Task Cancelling_the_caller_ends_the_handed_work_first()
    {
        Agent("writer");
        var runner = Runner(new StallingModel(Delegate("1", agent: "writer", task: "wait")));
        var id = Conversations.Create(spaceId: null).Id;
        var turn = Conversations.PostMessage(id, "go")!.TurnId;
        runner.Wake(id);
        var events = await _store.UntilAsync(id, entry => entry.Type == EventTypes.HandOffStarted);
        var child = TemporaryStore.Data<HandOffStartedData>(events[^1]).ConversationId;
        await _store.UntilAsync(child, entry => entry.Type == EventTypes.TurnStarted);

        await runner.CancelAsync(id, turn);
        await _store.UntilEndOfAsync(id, turn);

        var ended = TemporaryStore.Data<TurnCompletedData>(Assert.Single(_store.EventsOf(child, EventTypes.TurnCompleted)));
        Assert.Equal(TurnStatuses.Interrupted, ended.Status);
    }

    private static ModelOutput Delegate(string call, string task, string? agent = null, string? space = null) =>
        Calls(call, DelegateTool.Name, JsonSerializer.Serialize(new { agent, space, task }));

    private static ToolCompletedData Result(IEnumerable<ConversationEvent> events) =>
        TemporaryStore.Data<ToolCompletedData>(events.Single(entry => entry.Type == EventTypes.ToolCompleted));

    private TurnRunner Runner(IChatModel model)
    {
        var handOffs = new HandOffs(
            _store.Paths, Conversations, (id, turn) => _runner!.RunUntilEndOfAsync(id, turn), (id, turn) => _runner!.CancelAsync(id, turn));
        return _runner = new TurnRunner(
            Conversations, _store.Agent(model, DelegateTool.Create(_store.Paths, handOffs)), () => "test:default", _ => { }, scopes: _store.ScopeFor);
    }

    private async Task<List<ConversationEvent>> AnswerAsync(TurnRunner runner, Guid conversationId, string message)
    {
        var turn = Conversations.PostMessage(conversationId, message)!.TurnId;
        runner.Wake(conversationId);
        var events = await _store.UntilEndOfAsync(conversationId, turn);
        Assert.Equal(TurnStatuses.Completed, TemporaryStore.Data<TurnCompletedData>(events[^1]).Status);
        return events;
    }

    private void Agent(string name, string front = "", string? space = null)
    {
        var directory = Path.Combine(_store.Paths.AgentsDirectoryOf(space), name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, AgentLibrary.FileName), $"---\nname: {name}\ndescription: Test agent.\n{front}---\nWork.");
    }

    private void Space(string name, string front)
    {
        var directory = Path.Combine(_store.Paths.SpacesDirectory, name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, SpaceLibrary.FileName), $"---\nname: {name}\ndescription: Test space.\n{front}---\n");
    }

    private Guid IdOf(string name) => AgentLibrary.Scan(_store.Paths).Agents.Single(agent => agent.Name == name).Id;

    // Hands the work over, then never finishes answering it.
    // Hands work over on "go", holds the handed turn until let go, never answers "extra", and ends the caller's reply.
    private sealed class HeldModel(ModelOutput handOver) : IChatModel
    {
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async IAsyncEnumerable<ModelOutput> ReplyAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var last = request.Messages[^1];
            if (last.Role == MessageRoles.Tool)
            {
                yield return new ReplyText("Done.");
                yield return new ReplyEnd("stop", null);
                yield break;
            }

            if (last.Undated() == "go")
            {
                yield return handOver;
                yield return new ReplyEnd("tool_calls", null);
                yield break;
            }

            await (last.Undated() == "extra" ? Task.Delay(Timeout.Infinite, cancellationToken) : Release.Task.WaitAsync(cancellationToken));
            yield return new ReplyText("The handed work is done.");
            yield return new ReplyEnd("stop", null);
        }
    }

    private sealed class StallingModel(ModelOutput handOver) : IChatModel
    {
        public async IAsyncEnumerable<ModelOutput> ReplyAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            if (request.Messages[^1].Undated() == "wait")
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            yield return handOver;
            yield return new ReplyEnd("tool_calls", null);
        }
    }
}
