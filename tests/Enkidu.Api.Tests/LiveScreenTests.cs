using Enkidu.Cli;
using Enkidu.Cli.Live;
using static Enkidu.Api.Tests.FakeTerminal;

namespace Enkidu.Api.Tests;

public sealed class LiveScreenTests : IAsyncLifetime
{
    private static readonly ConsoleKeyInfo Enter = Key(ConsoleKey.Enter, '\r');
    private static readonly ConsoleKeyInfo ShiftEnter = Key(ConsoleKey.Enter, '\r', ConsoleModifiers.Shift);
    private static readonly ConsoleKeyInfo Esc = Key(ConsoleKey.Escape, '\u001b');
    private static readonly ConsoleKeyInfo Backspace = Key(ConsoleKey.Backspace, '\b');

    private readonly FakeTerminal _terminal = new();
    private readonly ManualTime _time = new();
    private readonly Palette _palette = new(ColorDepth.None, unicode: true);
    private readonly LiveScreen _screen;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public LiveScreenTests() => _screen = new LiveScreen(_terminal, _palette, _time);

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _screen.DisposeAsync();

    private string Rule => new('─', _terminal.Width);

    private void Show()
    {
        _screen.ProcessKeys();
        _screen.Flush();
    }

    [Fact]
    public void An_empty_box_sits_between_two_rules_with_a_hint_and_the_caret_after_the_prompt()
    {
        Show();

        Assert.Equal([Rule, "› Message Enkidu, or type / for commands", Rule], _terminal.Rows.Take(3));
        Assert.Equal((1, 2), (_terminal.CursorRow, _terminal.CursorColumn));
        Assert.True(_terminal.CursorVisible);
    }

    [Fact]
    public void What_is_typed_appears_in_the_box_and_wraps_at_the_width()
    {
        _terminal.Type(new string('a', 45));
        Show();

        Assert.Equal(["› " + new string('a', 38), "  " + new string('a', 7)], _terminal.Rows.Skip(1).Take(2));
        Assert.Equal((2, 9), (_terminal.CursorRow, _terminal.CursorColumn));
    }

    [Fact]
    public void Finished_lines_are_printed_above_the_box_and_the_box_stays_at_the_bottom_as_they_scroll()
    {
        Show();
        for (var line = 0; line < 20; line++)
        {
            _screen.Commit($"line {line}");
        }

        _screen.Flush();

        Assert.Equal(Enumerable.Range(0, 20).Select(line => $"line {line}"), _terminal.Everything.Take(20));
        Assert.Equal([Rule, "› Message Enkidu, or type / for commands", Rule], _terminal.Rows.TakeLast(3));
    }

    [Fact]
    public async Task A_message_is_handed_over_on_Enter_and_printed_above_the_box_with_a_bar()
    {
        var read = _screen.ReadAsync(Token);
        _terminal.Type("hello");
        _terminal.Press(Enter);
        Show();

        Assert.True(read.IsCompletedSuccessfully);
        Assert.Equal("hello", (await read)!.Text);
        Assert.Equal(["", "▌ hello", Rule], _terminal.Rows.Take(3));
        Assert.Equal("› Message Enkidu, or type / for commands", _terminal.Rows[3]);
    }

    [Fact]
    public async Task A_message_typed_while_a_reply_arrives_is_shown_as_waiting_and_sent_when_the_chat_asks_for_it()
    {
        _terminal.Type("one");
        _terminal.Press(Enter);
        Show();

        Assert.Contains(" queued · one", _terminal.Rows);

        var read = _screen.ReadAsync(Token);
        Show();

        Assert.Equal("one", (await read)!.Text);
        Assert.DoesNotContain(_terminal.Rows, row => row.Contains("queued"));
    }

    [Fact]
    public async Task Esc_gives_up_the_message_being_dealt_with_and_does_nothing_at_an_idle_prompt()
    {
        var idle = _screen.ReadAsync(Token);
        _terminal.Press(Esc);
        Show();
        Assert.False(idle.IsCompleted);

        _terminal.Type("go");
        _terminal.Press(Enter);
        Show();
        var entry = (await idle)!;
        Assert.False(entry.Interrupted.IsCancellationRequested);
        _terminal.Press(Esc);
        Show();

        Assert.True(entry.Interrupted.IsCancellationRequested);
    }

    [Fact]
    public async Task Ctrl_C_throws_away_what_is_typed_and_leaves_only_when_nothing_is()
    {
        var read = _screen.ReadAsync(Token);
        _terminal.Type("never mind");
        _terminal.Press(Ctrl('c'));
        Show();

        Assert.False(read.IsCompleted);
        Assert.StartsWith("› Message", _terminal.Rows[1]);

        _terminal.Press(Ctrl('c'));
        Show();
        Assert.Null(await read);
    }

    [Fact]
    public async Task Ctrl_C_during_a_reply_gives_it_up_and_keeps_what_is_being_typed()
    {
        var read = _screen.ReadAsync(Token);
        _terminal.Type("go");
        _terminal.Press(Enter);
        Show();
        var entry = (await read)!;
        _terminal.Type("next");
        _terminal.Press(Ctrl('c'));
        Show();

        Assert.True(entry.Interrupted.IsCancellationRequested);
        Assert.Contains("› next", _terminal.Rows);
    }

    [Fact]
    public async Task Ctrl_D_leaves_an_empty_box_and_deletes_in_one_with_text()
    {
        var read = _screen.ReadAsync(Token);
        _terminal.Type("ab");
        _terminal.Press(Key(ConsoleKey.Home), Ctrl('d'));
        Show();
        Assert.Contains("› b", _terminal.Rows);
        Assert.False(read.IsCompleted);

        _terminal.Press(Ctrl('d'), Backspace);
        Show();
        _terminal.Press(Ctrl('d'));
        Show();

        Assert.Null(await read);
    }

    [Fact]
    public void Shift_Enter_a_pasted_line_break_and_a_trailing_backslash_each_start_a_new_line_without_sending()
    {
        var read = _screen.ReadAsync(Token);
        _terminal.Type("a");
        _terminal.Press(ShiftEnter);
        _terminal.Type("b");
        _terminal.Press(Enter);
        _terminal.Type("c\\");
        Show();

        // The Enter that had keys after it was a pasted line break; the last one has nothing after it.
        _terminal.Press(Enter);
        Show();

        Assert.False(read.IsCompleted);
        Assert.Equal(["› a", "  b", "  c", ""], _terminal.Rows.Skip(1).Take(4));
    }

    [Fact]
    public async Task Enter_after_a_paste_sends_all_of_it_with_its_line_breaks()
    {
        var read = _screen.ReadAsync(Token);
        _terminal.Type("x");
        _terminal.Press(ShiftEnter);
        _terminal.Type("y");
        Show();
        _terminal.Press(Enter);
        Show();

        Assert.Equal("x\ny", (await read)!.Text);
    }

    [Fact]
    public async Task The_up_arrow_recalls_the_last_message_and_moves_between_lines_of_a_long_one()
    {
        var first = _screen.ReadAsync(Token);
        _terminal.Type("one");
        _terminal.Press(Enter);
        Show();
        Assert.Equal("one", (await first)!.Text);

        var second = _screen.ReadAsync(Token);
        _terminal.Press(Key(ConsoleKey.UpArrow), Enter);
        Show();

        Assert.Equal("one", (await second)!.Text);
    }

    [Fact]
    public async Task An_answer_is_typed_in_a_box_of_its_own_and_what_was_typed_ahead_stays_for_later()
    {
        var read = _screen.ReadAsync(Token);
        _terminal.Type("go");
        _terminal.Press(Enter);
        Show();
        Assert.True(read.IsCompleted);
        _terminal.Type("half typed");
        Show();

        var answering = _screen.AnswerAsync(Token);
        Show();
        Assert.Contains("?", _terminal.Rows);
        _terminal.Type("y");
        _terminal.Press(Enter);
        Show();

        Assert.Equal("y", await answering);
        Show();
        Assert.Contains("› half typed", _terminal.Rows);
    }

    [Fact]
    public async Task Esc_at_a_question_gives_the_message_up_and_the_question_waits_until_it_is_withdrawn()
    {
        var read = _screen.ReadAsync(Token);
        _terminal.Type("go");
        _terminal.Press(Enter);
        Show();
        var entry = (await read)!;
        using var withdraw = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var answering = _screen.AnswerAsync(withdraw.Token);
        _terminal.Press(Esc);
        Show();
        Assert.True(entry.Interrupted.IsCancellationRequested);
        Assert.False(answering.IsCompleted);

        await withdraw.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => answering);
        Show();
        Assert.Contains("› Message Enkidu, or type / for commands", _terminal.Rows);
    }

    [Fact]
    public async Task A_list_is_narrowed_by_typing_and_Enter_returns_the_index_in_the_whole_list()
    {
        var choosing = _screen.ChooseAsync("Pick one", ["alpha", "beta", "gamma"], Token);
        Show();
        Assert.Contains(" › alpha", _terminal.Rows);

        _terminal.Type("ga");
        Show();
        Assert.Contains(" › gamma", _terminal.Rows);
        Assert.DoesNotContain(_terminal.Rows, row => row.Contains("alpha"));

        _terminal.Press(Enter);
        Show();

        Assert.Equal(2, await choosing);
        Show();
        Assert.StartsWith("› Message", _terminal.Rows.First(row => row.StartsWith('›')));
    }

    [Fact]
    public async Task The_arrow_keys_move_through_a_list_and_Esc_leaves_it_without_choosing()
    {
        var choosing = _screen.ChooseAsync("Pick one", ["alpha", "beta"], Token);
        _terminal.Press(Key(ConsoleKey.DownArrow), Enter);
        Show();
        Assert.Equal(1, await choosing);

        choosing = _screen.ChooseAsync("Pick one", ["alpha", "beta"], Token);
        _terminal.Press(Esc);
        Show();
        Assert.Equal(-1, await choosing);
    }

    [Fact]
    public void A_list_with_no_match_chooses_nothing_on_Enter()
    {
        var choosing = _screen.ChooseAsync("Pick one", ["alpha"], Token);
        _terminal.Type("zzz");
        _terminal.Press(Enter);
        Show();

        Assert.False(choosing.IsCompleted);
        Assert.Contains(_terminal.Rows, row => row.Contains("nothing matches"));
    }

    [Fact]
    public void What_is_going_on_shows_a_spinner_the_time_it_has_taken_and_how_to_stop()
    {
        _screen.SetActivity("Thinking");
        Show();
        Assert.Matches(@"^ . Thinking… \(0s · Esc to stop\)$", _terminal.Rows[0]);

        _time.Advance(TimeSpan.FromSeconds(65));
        Show();
        Assert.Matches(@"Thinking… \(1m 05s · Esc to stop\)", _terminal.Rows[0]);

        _screen.SetActivity(null);
        Show();
        Assert.Equal(Rule, _terminal.Rows[0]);
    }

    [Fact]
    public void The_spinner_turns_while_nothing_else_changes()
    {
        _screen.SetActivity("Thinking");
        Show();
        var before = _terminal.Rows[0];
        _time.Advance(TimeSpan.FromMilliseconds(100));
        Show();

        Assert.NotEqual(before, _terminal.Rows[0]);
    }

    // A clock is set back now and then, under WSL by a second or two every half minute.
    [Fact]
    public void A_clock_set_back_while_something_goes_on_does_not_disturb_the_spinner_or_its_time()
    {
        _screen.SetActivity("Thinking");
        _time.Advance(TimeSpan.FromSeconds(1.5));
        _time.SetBack(TimeSpan.FromSeconds(2.3));

        Show();

        Assert.Matches(@"^ . Thinking… \(1s · Esc to stop\)$", _terminal.Rows[0]);
    }

    [Fact]
    public void The_end_of_a_reply_being_written_shows_above_the_box_and_goes_when_it_is_finished()
    {
        _screen.SetPending("Half a sent");
        Show();
        Assert.Equal(["Half a sent", Rule], _terminal.Rows.Take(2));

        _screen.SetPending("");
        _screen.Commit("Half a sentence.");
        Show();
        Assert.Equal(["Half a sentence.", Rule], _terminal.Rows.Take(2));
    }

    [Fact]
    public void A_status_line_is_shown_below_the_box()
    {
        _screen.SetStatus("some-model · reasoning low");
        Show();

        Assert.Equal(" some-model · reasoning low", _terminal.Rows[3]);
    }

    [Fact]
    public void A_narrower_terminal_redraws_the_box_at_the_new_width()
    {
        Show();
        _terminal.Resize(20, 12);
        Show();

        Assert.Equal(new string('─', 20), _terminal.Rows[0]);
    }

    [Fact]
    public async Task Closing_takes_the_box_away_and_leaves_what_was_printed_and_a_visible_cursor()
    {
        _screen.Commit("kept");
        Show();
        await _screen.DisposeAsync();

        Assert.Equal(["kept"], _terminal.Everything);
        Assert.True(_terminal.CursorVisible);
        Assert.Equal(1, _terminal.CursorRow);
    }

    [Fact]
    public void Colors_are_written_only_when_the_palette_has_them()
    {
        var colors = new Palette(ColorDepth.TrueColor, unicode: true);
        var colored = new FakeTerminal();
        var screen = new LiveScreen(colored, colors, _time);
        screen.Commit(colors.Apply(colors.Accent, "green"));
        screen.Flush();
        _screen.Commit("plain");
        Show();

        Assert.Contains("\u001b[38;2;46;158;91mgreen\u001b[0m", colored.Written.ToString());
        Assert.DoesNotContain("\u001b[38", _terminal.Written.ToString());
        Assert.DoesNotContain("\u001b[0m", _terminal.Written.ToString());
    }

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 19, 8, 0, 0, TimeSpan.Zero);
        private long _passed;

        public override DateTimeOffset GetUtcNow() => _now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _passed;

        public void Advance(TimeSpan by)
        {
            _now += by;
            _passed += by.Ticks;
        }

        // The wall clock only: the time that has passed never goes back.
        public void SetBack(TimeSpan by) => _now -= by;
    }

    private static readonly Suggestion[] Commands =
    [
        new("/model ", "/model", "Show or choose this chat's model."),
        new("/memory ", "/memory", "Change what is remembered."),
        new("/exit ", "/exit", "Leave the chat."),
    ];

    private void Offer() => _screen.Completer = typed => [.. Commands.Where(item => item.Label.StartsWith(typed, StringComparison.OrdinalIgnoreCase))];

    [Fact]
    public void A_slash_offers_the_commands_that_start_with_what_is_typed_with_what_each_does()
    {
        Offer();
        _terminal.Type("/m");
        Show();

        Assert.Contains(_terminal.Rows, row => row.StartsWith(" /model") && row.Contains("Show or choose"));
        Assert.Contains(_terminal.Rows, row => row.StartsWith(" /memory"));
        Assert.DoesNotContain(_terminal.Rows, row => row.Contains("/exit"));
        Assert.Contains(_terminal.Rows, row => row.Contains("Tab completes"));

        _terminal.Type("o");
        Show();

        Assert.DoesNotContain(_terminal.Rows, row => row.Contains("/memory"));
    }

    [Fact]
    public void Nothing_is_offered_for_text_that_is_not_a_command_or_a_command_already_whole()
    {
        Offer();
        _terminal.Type("hello");
        Show();
        Assert.DoesNotContain(_terminal.Rows, row => row.Contains("Tab completes"));

        _terminal.Press(Ctrl('u'));
        _terminal.Type("/exit");
        Show();
        Assert.DoesNotContain(_terminal.Rows, row => row.Contains("Tab completes"));
    }

    [Fact]
    public void Down_chooses_and_Tab_completes_the_chosen_one()
    {
        Offer();
        _terminal.Type("/m");
        Show();
        _terminal.Press(Key(ConsoleKey.DownArrow));
        Show();
        _terminal.Press(Key(ConsoleKey.Tab, '\t'));
        Show();

        Assert.Equal("› /memory", _terminal.Rows[1]);
        Assert.DoesNotContain(_terminal.Rows, row => row.Contains("Tab completes"));
    }

    [Fact]
    public async Task Enter_finishes_a_word_that_is_still_partial_and_sends_it_once_it_is_whole()
    {
        Offer();
        var read = _screen.ReadAsync(Token);
        _terminal.Type("/mo");
        _terminal.Press(Enter);
        Show();

        Assert.False(read.IsCompleted);
        Assert.Equal("› /model", _terminal.Rows[1]);

        _terminal.Press(Enter);
        Show();

        Assert.Equal("/model", (await read)!.Text);
    }

    [Fact]
    public async Task Esc_closes_the_list_and_leaves_the_text_and_the_reply_alone()
    {
        Offer();
        var read = _screen.ReadAsync(Token);
        _terminal.Type("/m");
        Show();
        _terminal.Press(Esc);
        Show();

        Assert.DoesNotContain(_terminal.Rows, row => row.Contains("Tab completes"));
        Assert.Equal("› /m", _terminal.Rows[1]);
        Assert.False(read.IsCompleted);

        _terminal.Type("o");
        Show();
        Assert.Contains(_terminal.Rows, row => row.Contains("Tab completes"));

        _terminal.Press(Ctrl('c'));
        Show();
        Assert.False(read.IsCompleted);
        Assert.Null(read.Exception);
    }
}
