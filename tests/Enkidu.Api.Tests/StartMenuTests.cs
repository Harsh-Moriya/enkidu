using Enkidu.Cli;
using Enkidu.Contracts;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class StartMenuTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();
    private readonly List<(string Title, string[] Labels)> _shown = [];
    private ServiceClient _service = null!;

    public async ValueTask InitializeAsync()
    {
        await _host.StartAsync(new ScriptedModel());
        _service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));
    }

    public async ValueTask DisposeAsync()
    {
        _service.Dispose();
        await _host.DisposeAsync();
    }

    // Answers each list in turn with the index it is given, and records what the lists showed.
    private ChooseEntry Picks(params int[] indexes)
    {
        var next = 0;
        return (title, labels, _) =>
        {
            _shown.Add((title, [.. labels]));
            return Task.FromResult(indexes[next++]);
        };
    }

    private Task<StartChoice> RunAsync(ChooseEntry choose) => StartMenu.RunAsync(_service, choose, ApiTestHost.Cancellation);

    private void AddFile(string relative, string text)
    {
        var file = Path.Combine(_host.Paths.Home, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    [Fact]
    public async Task A_new_install_offers_a_new_chat_more_and_quit_and_nothing_to_continue()
    {
        var choice = await RunAsync(Picks(0));

        Assert.Equal(new StartChoice.NewChat(), choice);
        var (title, labels) = Assert.Single(_shown);
        Assert.Equal("What would you like to do?", title);
        Assert.Collection(labels, label => Assert.StartsWith("New chat", label), label => Assert.StartsWith("More", label), label => Assert.StartsWith("Quit", label));
    }

    [Fact]
    public async Task Quit_and_Esc_both_leave()
    {
        Assert.IsType<StartChoice.Quit>(await RunAsync(Picks(2)));
        Assert.IsType<StartChoice.Quit>(await RunAsync(Picks(-1)));
    }

    [Fact]
    public async Task An_earlier_chat_can_be_picked_and_Esc_in_its_list_goes_back_to_the_menu()
    {
        var chat = await _service.CreateConversationAsync(_host.Paths.Home, ApiTestHost.Cancellation);
        await _service.PostMessageAsync(chat.Id, "hello", ApiTestHost.Cancellation);
        // A chat is listed once it has something said in it.
        while ((await _service.ListConversationsAsync(ArchiveFilters.Exclude, query: null, limit: 10, ApiTestHost.Cancellation)).Count == 0)
        {
            await Task.Delay(50, ApiTestHost.Cancellation);
        }

        // Continue (index 1), Esc, Continue again, the first chat.
        var choice = await RunAsync(Picks(1, -1, 1, 0));

        Assert.Equal(new StartChoice.Resume(chat.Id), choice);
        Assert.Equal(["What would you like to do?", "Carry on with which chat?", "What would you like to do?", "Carry on with which chat?"], _shown.Select(shown => shown.Title));
    }

    [Fact]
    public async Task Spaces_and_agents_are_offered_only_when_there_are_some()
    {
        AddFile("spaces/work/SPACE.md", "---\nname: work\ndescription: Day job.\n---\n");
        AddFile("agents/writer/AGENT.md", "---\nname: writer\ndescription: Takes notes.\n---\n");

        // The space entry, then its first space.
        var inSpace = Assert.IsType<StartChoice.NewChat>(await RunAsync(Picks(1, 0)));
        Assert.Equal("work", inSpace.Space!.Name);
        Assert.Null(inSpace.Agent);
        Assert.Contains(_shown[0].Labels, label => label.StartsWith("New chat in a space"));
        Assert.Contains(_shown[0].Labels, label => label.StartsWith("New chat with an agent"));

        // The agent entry, then its first agent.
        var withAgent = Assert.IsType<StartChoice.NewChat>(await RunAsync(Picks(2, 0)));
        Assert.Equal("writer", withAgent.Agent!.Name);
        Assert.False(withAgent.Agent.Orchestrator);
    }

    [Fact]
    public async Task More_runs_the_command_that_lists_what_was_picked()
    {
        // More is third from the top on a new install; the commands follow in the order they are listed.
        var usage = Assert.IsType<StartChoice.Run>(await RunAsync(Picks(1, 0)));
        Assert.Equal(["usage"], usage.Arguments);

        var chats = Assert.IsType<StartChoice.Run>(await RunAsync(Picks(1, 7)));
        Assert.Equal(["chats", "list"], chats.Arguments);

        // Esc in More goes back to the first list, which then quits.
        Assert.IsType<StartChoice.Quit>(await RunAsync(Picks(1, -1, -1)));
    }

    [Fact]
    public async Task A_command_from_the_menu_is_run_and_then_the_menu_comes_again_until_a_session_ends_without_one()
    {
        var events = new List<string>();
        var sessions = new Queue<string[]?>([["usage"], ["chats", "list"], null]);

        await StartMenu.LoopAsync(
            first =>
            {
                events.Add(first ? "session first" : "session again");
                return Task.FromResult(sessions.Dequeue());
            },
            command =>
            {
                events.Add("run " + string.Join(' ', command));
                return Task.CompletedTask;
            },
            () => events.Add("key"));

        Assert.Equal(
            ["session first", "run usage", "key", "session again", "run chats list", "key", "session again"],
            events);
    }

    [Fact]
    public async Task A_session_that_ends_at_once_runs_nothing_and_waits_for_no_key()
    {
        var ran = false;

        await StartMenu.LoopAsync(_ => Task.FromResult<string[]?>(null), _ => { ran = true; return Task.CompletedTask; }, () => ran = true);

        Assert.False(ran);
    }
}
