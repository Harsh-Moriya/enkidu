using System.Net.Http.Json;
using Enkidu.Contracts;
using Enkidu.Cli;
using Enkidu.Cli.Live;
using Enkidu.Core.Models;
using Enkidu.Core.Tests;
using static Enkidu.Api.Tests.FakeTerminal;

namespace Enkidu.Api.Tests;

/// <summary>A whole chat on the live screen: what is typed, what the model says, and what a person sees.</summary>
public sealed class LiveChatTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();
    private readonly ScriptedModel _model = new();
    private readonly FakeTerminal _terminal = new(50, 14);
    private readonly CancellationTokenSource _deadline = CancellationTokenSource.CreateLinkedTokenSource(ApiTestHost.Cancellation);
    private LiveScreen? _live;
    private Task _chat = Task.CompletedTask;

    public async ValueTask InitializeAsync()
    {
        _deadline.CancelAfter(TimeSpan.FromSeconds(30));
        await _host.StartAsync(_model);
    }

    // The chat starts when a test says so, once the model it will talk to is in place.
    private void Begin()
    {
        _live = new LiveScreen(_terminal, new Palette(ColorDepth.None, unicode: true));
        _live.Start();
        var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));
        Directory.CreateDirectory(_host.Paths.Home);
        var screen = new ChatScreen(_live);
        _chat = Task.Run(async () =>
        {
            using (service)
            {
                await new ChatSession(service, _host.Paths.Home, _live.ReadAsync, _live.AnswerAsync, screen, choose: _live.ChooseAsync)
                    .RunAsync(_deadline.Token);
            }
        });
    }

    public async ValueTask DisposeAsync()
    {
        await _deadline.CancelAsync();
        if (_live is not null)
        {
            await _live.DisposeAsync();
        }

        await _host.DisposeAsync();
        _deadline.Dispose();
    }

    [Fact]
    public async Task A_message_is_shown_with_a_bar_its_reply_follows_and_the_box_stays_below()
    {
        _model.Answer("hello", "Hi there, how can I help?");
        Begin();

        _terminal.Type("hello");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        await UntilAsync(() => _terminal.Everything.Contains("Hi there, how can I help?"));

        var shown = _terminal.Everything;
        Assert.True(Array.IndexOf(shown, "▌ hello") < Array.IndexOf(shown, "Hi there, how can I help?"), string.Join("\n", shown));
        Assert.Contains(shown, row => row.Contains("/help"));
        await UntilAsync(() => _terminal.Rows.Any(row => row.StartsWith("› Message Enkidu")));
        await UntilAsync(() => _terminal.Rows.Any(row => row.Contains("reasoning")));
        // The reply is on screen a moment before its turn is over.
        await UntilAsync(() => !_terminal.Rows.Any(row => row.Contains("Esc to stop")));
    }

    [Fact]
    public async Task A_message_typed_while_the_reply_is_being_written_waits_and_is_sent_after_it()
    {
        var first = _model.ReplyTo("one");
        _model.Answer("two", "Second answer.");
        Begin();

        _terminal.Type("one");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        first.TryWrite("The first, ");
        await UntilAsync(() => _terminal.Rows.Any(row => row.Contains("The first,")) && _terminal.Rows.Any(row => row.Contains("Esc to stop")));

        _terminal.Type("two");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        await UntilAsync(() => _terminal.Rows.Contains(" queued · two"));

        first.TryWrite("long one.");
        first.Complete();
        await UntilAsync(() => _terminal.Everything.Contains("Second answer."));

        var shown = _terminal.Everything;
        Assert.Equal(
            ["▌ one", "The first, long one.", "", "▌ two", "Second answer."],
            shown.SkipWhile(row => row != "▌ one").Take(5));
    }

    [Fact]
    public async Task Tool_work_is_said_in_one_line_and_the_calls_themselves_are_not_shown()
    {
        var model = new ListedModel(
            [ListedModel.Calls("1", "read_file", """{"path":"notes.txt"}"""), new ReplyEnd("tool_calls", null)],
            [ListedModel.Calls("2", "read_file", """{"path":"more.txt"}"""), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("It is heron."));
        await _host.StartAsync(model);
        File.WriteAllText(Path.Combine(_host.Paths.Home, "notes.txt"), "codename: heron");
        File.WriteAllText(Path.Combine(_host.Paths.Home, "more.txt"), "more");
        Begin();

        _terminal.Type("which?");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        await UntilAsync(() => _terminal.Everything.Contains("It is heron."));

        var shown = _terminal.Everything;
        Assert.Contains("✓ Read 2 files", shown);
        Assert.DoesNotContain(shown, row => row.Contains("read_file") || row.Contains("{\"path\""));
        Assert.True(Array.IndexOf(shown, "✓ Read 2 files") < Array.IndexOf(shown, "It is heron."));
    }

    [Fact]
    public async Task Details_shows_the_calls_as_the_model_made_them()
    {
        var model = new ListedModel(
            [ListedModel.Calls("1", "read_file", """{"path":"notes.txt"}"""), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("Done."));
        await _host.StartAsync(model);
        File.WriteAllText(Path.Combine(_host.Paths.Home, "notes.txt"), "x");
        Begin();

        _terminal.Type("/details on");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        await UntilAsync(() => _terminal.Everything.Contains("(Tool calls are shown as the model made them.)"));
        _terminal.Type("go");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        await UntilAsync(() => _terminal.Everything.Contains("Done."));

        Assert.Contains("(read_file {\"path\":\"notes.txt\"})", _terminal.Everything);
    }

    [Fact]
    public async Task A_reply_is_formatted_block_by_block_and_a_block_is_raw_while_it_is_still_arriving()
    {
        var reply = _model.ReplyTo("md");
        Begin();

        _terminal.Type("md");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        reply.TryWrite("# Title\n\nSome **bol");
        await UntilAsync(() => _terminal.Everything.Contains("Title") && _terminal.Rows.Contains("Some **bol"));
        Assert.DoesNotContain("# Title", _terminal.Everything);

        reply.TryWrite("d** words.\n\n- one\n- two\n");
        await UntilAsync(() => _terminal.Everything.Contains("Some bold words."));
        Assert.Contains("- two", _terminal.Rows);

        reply.Complete();
        await UntilAsync(() => _terminal.Everything.Contains("• two"));
        var shown = _terminal.Everything.SkipWhile(row => row != "Title").Take(7).ToArray();
        Assert.Equal(["Title", "", "Some bold words.", "", "• one", "• two"], shown.Take(6));
    }

    [Fact]
    public async Task A_code_fence_is_held_until_it_is_closed()
    {
        var reply = _model.ReplyTo("code");
        Begin();

        _terminal.Type("code");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        reply.TryWrite("Here:\n\n```py\nprint(1)\n\nprint(2)\n");
        await UntilAsync(() => _terminal.Everything.Contains("Here:") && _terminal.Rows.Contains("print(2)"));
        Assert.DoesNotContain("  print(1)", _terminal.Everything);

        reply.TryWrite("```\nDone.\n");
        await UntilAsync(() => _terminal.Everything.Contains("  print(2)"));
        Assert.DoesNotContain("```py", _terminal.Everything);
        Assert.Contains("py", _terminal.Everything);
        Assert.Contains("  print(1)", _terminal.Everything);
        Assert.True(Array.IndexOf(_terminal.Everything, "  print(1)") + 2 == Array.IndexOf(_terminal.Everything, "  print(2)"));
    }

    [Fact]
    public async Task A_slash_offers_the_chats_commands_and_Tab_completes_one()
    {
        Begin();
        await UntilAsync(() => _live!.Completer is not null);

        _terminal.Type("/ag");
        await UntilAsync(() => _terminal.Rows.Any(row => row.StartsWith(" /agent")));
        Assert.DoesNotContain(_terminal.Rows, row => row.StartsWith(" /resume"));
        _terminal.Press(Key(ConsoleKey.Tab, '\t'));
        await UntilAsync(() => _terminal.Rows.Contains("› /agent"));
    }

    [Fact]
    public async Task Resume_without_an_id_picks_from_the_recent_chats_and_giving_up_changes_nothing()
    {
        _model.Answer("hello", "Hi there.");
        Begin();

        _terminal.Type("hello");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        await UntilAsync(() => _terminal.Everything.Contains("Hi there.") && !_terminal.Rows.Any(row => row.Contains("Esc to stop")));

        _terminal.Type("/resume");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        await UntilAsync(() => _terminal.Rows.Any(row => row.Contains("Carry on with which chat?")));
        _terminal.Press(Key(ConsoleKey.Escape, '\u001b'));
        await UntilAsync(() => _terminal.Everything.Contains("(Nothing changed.)"));

        _terminal.Type("/resume");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        await UntilAsync(() => _terminal.Rows.Any(row => row.Contains("Carry on with which chat?")));
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        await UntilAsync(() => _terminal.Everything.Any(row => row.StartsWith("Resuming:")));
        Assert.Contains("▌ hello", _terminal.Everything);
    }

    [Fact]
    public async Task The_status_line_gains_the_context_used_and_the_cost_once_a_reply_is_done()
    {
        _model.Usage = new ModelUsage(1000, 50, 0.0123);
        _model.Answer("hello", "Hi there.");
        _terminal.Resize(100, 14);
        Begin();
        await UntilAsync(() => _terminal.Rows.Any(row => row.Contains("reasoning default")));
        Assert.DoesNotContain(_terminal.Rows, row => row.Contains("context"));

        _terminal.Type("hello");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));

        await UntilAsync(() => _terminal.Rows.Any(row => row.Contains("reasoning default · context <1% · $0.012")));

        // There is no room here to say what a part leaves out, so a chat with a call that has no price shows no cost.
        _model.Usage = new ModelUsage(1000, 50, null);
        _model.Answer("again", "Hello again.");
        _terminal.Type("again");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));

        await UntilAsync(() => _terminal.Everything.Any(row => row.Contains("Hello again."))
            && _terminal.Rows.Any(row => row.Contains("reasoning default · context"))
            && !_terminal.Rows.Any(row => row.Contains("$0.0")));
    }

    [Fact]
    public async Task A_change_waits_in_a_panel_with_its_lines_counted_and_is_made_only_after_a_yes()
    {
        var file = Path.Combine(_host.Paths.Home, "plan.txt");
        var arguments = System.Text.Json.JsonSerializer.Serialize(new { path = file, old_text = "two", new_text = "2‮" });
        var model = new ListedModel(
            [ListedModel.Calls("1", "edit_file", arguments), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("Done."));
        await _host.StartAsync(model);
        File.WriteAllText(file, "one\ntwo\n\tthree\n");
        _terminal.Resize(70, 20);
        Begin();

        _terminal.Type("edit it");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        await UntilAsync(() => _terminal.Rows.Any(row => row.Contains("y yes · n no")));

        Assert.Contains(_terminal.Everything, row => row.StartsWith("● edit_file asks for your approval") && row.EndsWith("+1 -1"));
        Assert.Contains("▎ @@ line 2 @@", _terminal.Everything);
        Assert.Contains("▎ - two", _terminal.Everything);
        Assert.Contains("▎ + 2\\u{202E}", _terminal.Everything);
        Assert.Equal("one\ntwo\n\tthree\n", File.ReadAllText(file));

        _terminal.Type("y");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        await UntilAsync(() => _terminal.Everything.Contains("Done."));

        Assert.Equal("one\n2‮\n\tthree\n", File.ReadAllText(file));
    }

    [Fact]
    public async Task The_chat_opens_with_a_greeting_and_leaves_a_line_saying_how_to_come_back()
    {
        _model.Answer("hello", "Hi there.");
        _terminal.Resize(80, 14);
        Begin();
        await UntilAsync(() => _terminal.Everything.Any(row => row.Contains("Enkidu")));
        Assert.Contains(_terminal.Everything, row => row.Contains(_host.Paths.Home[..20]));

        _terminal.Type("hello");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        await UntilAsync(() => _terminal.Everything.Contains("Hi there."));
        // Ctrl+D is taken as a request to leave only once the box is back to waiting, which is after the status line is read.
        await UntilAsync(() => !_terminal.Rows.Any(row => row.Contains("Esc to stop")) && _terminal.Rows.Any(row => row.Contains("deepseek")));
        // The status line is shown a moment before the chat is waiting again, so it is pressed until the chat leaves.
        await UntilAsync(() =>
        {
            _terminal.Press(Ctrl('d'));
            return _chat.IsCompleted;
        });
        await _live!.DisposeAsync();

        Assert.True(_terminal.Everything.Any(row => row.StartsWith("Resume this chat with: enkidu chat --resume ") && row.Length == "Resume this chat with: enkidu chat --resume ".Length + 8), string.Join("\n", _terminal.Everything));
    }

    [Fact]
    public async Task A_chat_that_was_never_spoken_in_leaves_no_line_about_coming_back()
    {
        Begin();
        await UntilAsync(() => _terminal.Rows.Any(row => row.StartsWith("› Message Enkidu")));
        _terminal.Press(Ctrl('d'));
        await _chat.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await _live!.DisposeAsync();

        Assert.DoesNotContain(_terminal.Everything, row => row.StartsWith("Resume this chat"));
    }

    [Fact]
    public async Task Rename_titles_the_chat_copy_puts_the_last_reply_on_the_clipboard_and_clear_clears()
    {
        _model.Answer("hello", "Hi there.");
        Begin();

        _terminal.Type("hello");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        await UntilAsync(() => _terminal.Everything.Contains("Hi there.") && !_terminal.Rows.Any(row => row.Contains("Esc to stop")));

        _terminal.Type("/rename My plan");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        await UntilAsync(() => _terminal.Everything.Contains("(The chat is renamed.)"));
        var chats = (await _host.Client.GetFromJsonAsync<ConversationList>(ApiV1.Conversations, ApiTestHost.Cancellation))!.Items;
        Assert.Equal("My plan", Assert.Single(chats).Title);

        _terminal.Type("/copy");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        await UntilAsync(() => _terminal.Written.ToString().Contains("\u001b]52;c;" + Convert.ToBase64String("Hi there."u8.ToArray()) + "\u0007"));
        await UntilAsync(() => _terminal.Everything.Any(row => row.StartsWith("(Copied the last reply, 9 characters.")));

        var before = _terminal.Written.Length;
        _terminal.Type("/clear");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        await UntilAsync(() => _terminal.Written.ToString(before, _terminal.Written.Length - before).Contains("\u001b[2J"));
    }

    [Fact]
    public async Task New_starts_another_chat_whose_messages_do_not_join_the_first()
    {
        _model.Answer("one", "First.");
        _model.Answer("two", "Second.");
        Begin();

        _terminal.Type("one");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        await UntilAsync(() => _terminal.Everything.Contains("First.") && !_terminal.Rows.Any(row => row.Contains("Esc to stop")));
        _terminal.Type("/new");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        await UntilAsync(() => _terminal.Everything.Contains("(A new chat.)"));
        _terminal.Type("two");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        await UntilAsync(() => _terminal.Everything.Contains("Second."));

        await UntilAsync(() => _model.Requests.Count == 2);
        Assert.DoesNotContain(_model.Requests.Last().Messages, message => message.Content.Contains("First."));
    }

    [Fact]
    public async Task A_very_narrow_window_still_shows_the_chat_without_the_live_part_drifting()
    {
        _model.Answer("hello", "A **long** reply that has to wrap in a window this small.");
        _terminal.Resize(22, 16);
        Begin();
        await UntilAsync(() => _live!.Completer is not null);

        _terminal.Type("/m");
        await UntilAsync(() => _terminal.Rows.Any(row => row.StartsWith(" /model")));
        _terminal.Press(Key(ConsoleKey.Escape, '\u001b'));
        _terminal.Press(Ctrl('u'));
        _terminal.Type("hello");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        await UntilAsync(() => _terminal.Everything.Contains("A long reply that has"));
        await UntilAsync(() => !_terminal.Rows.Any(row => row.Contains("Esc to stop")) && _terminal.Rows.Any(row => row.Contains("deepseek")));

        var rule = new string('─', 22);
        Assert.Equal(2, _terminal.Rows.Count(row => row == rule));
        Assert.Contains("A long reply that has", _terminal.Everything);
    }

    [Fact]
    public async Task The_start_menu_shows_under_the_banner_and_a_chat_starts_only_when_one_is_chosen()
    {
        _model.Answer("hello", "Hi there.");
        _terminal.Resize(110, 24);
        _live = new LiveScreen(_terminal, new Palette(ColorDepth.None, unicode: true));
        _live.Start();
        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));
        var screen = new ChatScreen(_live);
        screen.Welcome("0.1.0", _host.Paths.Home);

        var menu = Task.Run(() => StartMenu.RunAsync(service, _live.ChooseAsync, _deadline.Token));
        await UntilAsync(() => _terminal.Rows.Any(row => row.Contains("What would you like to do?")));

        var rows = _terminal.Rows;
        Assert.Contains(rows, row => row.StartsWith("╭─ Enkidu 0.1.0"));
        Assert.Contains(rows, row => row.Contains("█") && row.Contains("/"));
        Assert.Contains(rows, row => row.Contains("New chat"));
        Assert.Contains(rows, row => row.Contains("Quit"));
        // Nothing has been said to the service: no chat exists until one is chosen.
        Assert.Empty(await service.ListConversationsAsync(ArchiveFilters.All, query: null, limit: 10, _deadline.Token));
        Assert.False(menu.IsCompleted);

        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        Assert.Equal(new StartChoice.NewChat(), await menu.WaitAsync(TimeSpan.FromSeconds(10), _deadline.Token));

        // The chat then goes on under the same banner, which is not drawn a second time.
        _chat = new ChatSession(service, _host.Paths.Home, _live.ReadAsync, _live.AnswerAsync, screen, choose: _live.ChooseAsync).RunAsync(_deadline.Token);
        await UntilAsync(() => _terminal.Rows.Any(row => row.StartsWith("› Message Enkidu")));
        Assert.Single(_terminal.Everything, row => row.StartsWith("╭─ Enkidu"));
    }

    [Fact]
    public async Task The_sign_is_drawn_as_a_picture_beside_the_letters_and_the_box_is_not_disturbed()
    {
        _terminal.Resize(110, 24);
        _live = new LiveScreen(_terminal, new Palette(ColorDepth.TrueColor, unicode: true));
        _live.Start();
        var screen = new ChatScreen(_live, new Graphics(10, 20));
        screen.Welcome("0.1.0", _host.Paths.Home);
        // The picture follows the box, so both are waited for.
        await UntilAsync(() => _terminal.Rows.Any(row => row.StartsWith("› Message Enkidu")) && _terminal.Pictures.Any());

        var picture = Assert.Single(_terminal.Pictures);
        var shown = _terminal.Everything;
        // Its corner is at the row above the letters and just inside the frame, and the sequence is the sign's.
        Assert.Equal(Array.FindIndex(shown, row => row.Contains("█▀▀▀")) - 1, picture.Row);
        Assert.Equal(2, picture.Column);
        Assert.StartsWith("\u001bP0;1;0q", picture.Sequence);
        // Nothing printed after it landed in the wrong place: the frame closes and the box is under it.
        Assert.StartsWith("╰", shown.Last(row => row.StartsWith('╰')));
        Assert.Contains(_terminal.Rows, row => row.StartsWith("› Message Enkidu"));
    }

    [Fact]
    public async Task Esc_stops_a_reply_and_the_chat_goes_on()
    {
        var first = _model.ReplyTo("long");
        _model.Answer("next", "Fine.");
        Begin();

        _terminal.Type("long");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        first.TryWrite("Starting to write");
        await UntilAsync(() => _terminal.Rows.Any(row => row.Contains("Esc to stop")));
        _terminal.Press(Key(ConsoleKey.Escape, '\u001b'));
        await UntilAsync(() => _terminal.Everything.Contains("(The reply was interrupted.)"));

        _terminal.Type("next");
        _terminal.Press(Key(ConsoleKey.Enter, '\r'));
        await UntilAsync(() => _terminal.Everything.Contains("Fine."));
    }

    [Fact]
    public async Task Ctrl_D_at_an_empty_box_ends_the_chat()
    {
        Begin();
        await UntilAsync(() => _terminal.Rows.Any(row => row.StartsWith("› Message Enkidu")));
        _terminal.Press(Ctrl('d'));

        await _chat.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    private static async Task UntilAsync(Func<bool> happened)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        while (!happened())
        {
            await Task.Delay(20, deadline.Token);
        }
    }
}
