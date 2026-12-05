using System.Collections.Concurrent;
using Enkidu.Cli;
using PrettyPrompt.Consoles;

namespace Enkidu.Api.Tests;

public sealed class LineEditorTests
{
    private static readonly ConsoleKeyInfo Enter = Key(ConsoleKey.Enter, '\r');
    private static readonly ConsoleKeyInfo ShiftEnter = Key(ConsoleKey.Enter, '\r', ConsoleModifiers.Shift);
    private static readonly ConsoleKeyInfo Up = Key(ConsoleKey.UpArrow);
    private static readonly ConsoleKeyInfo Home = Key(ConsoleKey.Home);
    private static readonly ConsoleKeyInfo CtrlC = Key(ConsoleKey.C, '\u0003', ConsoleModifiers.Control);
    private static readonly ConsoleKeyInfo CtrlD = Key(ConsoleKey.D, '\u0004', ConsoleModifiers.Control);

    private readonly Keyboard _keyboard = new();

    [Fact]
    public async Task A_message_can_span_lines_and_be_recalled()
    {
        await using var editor = new LineEditor(_keyboard);
        _keyboard.Type("one");
        _keyboard.Press(ShiftEnter);
        _keyboard.Type("two");
        _keyboard.Press(Enter, Up, Enter);

        Assert.Equal("one\ntwo", (await ReadAsync(editor))?.Text);
        Assert.Equal("one\ntwo", (await ReadAsync(editor))?.Text);
    }

    [Fact]
    public async Task Ctrl_C_throws_away_what_is_typed_and_leaves_when_nothing_is()
    {
        await using var editor = new LineEditor(_keyboard);
        _keyboard.Type("never mind");
        _keyboard.Press(CtrlC, CtrlC);

        Assert.Equal("", (await ReadAsync(editor))?.Text);
        Assert.Null(await ReadAsync(editor));
    }

    [Fact]
    public async Task Ctrl_D_deletes_in_a_message_and_leaves_an_empty_prompt()
    {
        await using var editor = new LineEditor(_keyboard);
        _keyboard.Type("ab");
        _keyboard.Press(Home, CtrlD, Enter, CtrlD);

        Assert.Equal("b", (await ReadAsync(editor))?.Text);
        Assert.Null(await ReadAsync(editor));
    }

    [Fact]
    public async Task Esc_during_a_reply_asks_it_to_stop_and_other_keys_reach_the_next_prompt()
    {
        await using var editor = new LineEditor(_keyboard);
        _keyboard.Type("go");
        _keyboard.Press(Enter);
        var entry = (await ReadAsync(editor))!;
        Assert.False(entry.Interrupted.IsCancellationRequested);
        var asked = new TaskCompletionSource();
        using var registration = entry.Interrupted.Register(asked.SetResult);

        _keyboard.PressAhead(Key(ConsoleKey.X, 'x'), Key(ConsoleKey.Escape, '\u001b'), Key(ConsoleKey.Y, 'y'));
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        _keyboard.Press(Enter);

        Assert.Equal("xy", (await ReadAsync(editor))?.Text);
    }

    [Fact]
    public async Task An_answer_is_made_only_of_keys_pressed_after_it_was_asked_for()
    {
        await using var editor = new LineEditor(_keyboard);
        _keyboard.Type("go");
        _keyboard.Press(Enter);
        var entry = (await ReadAsync(editor))!;
        _keyboard.PressAhead(Key(ConsoleKey.A, 'a'), Enter);

        var answering = Task.Run(() => editor.AnswerAsync(TestContext.Current.CancellationToken));
        await UntilAsync(() => _keyboard.Shown.Contains("? "));
        _keyboard.PressAhead(
            Key(ConsoleKey.N, 'n'), Key(ConsoleKey.Backspace, '\b'), Key(ConsoleKey.Backspace, '\b'), Key(ConsoleKey.Y, 'y'), Enter);
        var answer = await answering.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal("y", answer);
        // What is typed is shown, and taken back again.
        Assert.Contains("? n\b \by\n", _keyboard.Shown);
        Assert.False(entry.Interrupted.IsCancellationRequested);
        // Esc is still listened for while the rest of the reply arrives.
        var givenUp = new TaskCompletionSource();
        using var registration = entry.Interrupted.Register(givenUp.SetResult);
        _keyboard.PressAhead(Key(ConsoleKey.Escape, '\u001b'));
        await givenUp.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        // What was typed ahead was left for the next prompt.
        Assert.Equal("a", (await ReadAsync(editor))?.Text);
    }

    [Fact]
    public async Task Esc_at_a_question_gives_the_message_up_and_the_question_is_read_until_withdrawn()
    {
        await using var editor = new LineEditor(_keyboard);
        _keyboard.Type("go");
        _keyboard.Press(Enter);
        var entry = (await ReadAsync(editor))!;
        using var withdraw = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var answering = Task.Run(() => editor.AnswerAsync(withdraw.Token));
        await UntilAsync(() => _keyboard.Shown.Contains("? "));
        _keyboard.PressAhead(Key(ConsoleKey.Escape, '\u001b'));
        await UntilAsync(() => entry.Interrupted.IsCancellationRequested);
        Assert.False(answering.IsCompleted);
        await withdraw.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => answering);
    }

    private static async Task UntilAsync(Func<bool> happened)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        while (!happened())
        {
            await Task.Delay(10, deadline.Token);
        }
    }

    // Reading keys blocks, so a prompt that wants more of them than were pressed must not block the test.
    private static Task<ChatEntry?> ReadAsync(LineEditor editor) =>
        Task.Run(() => editor.ReadAsync(TestContext.Current.CancellationToken))
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

    private static ConsoleKeyInfo Key(ConsoleKey key, char character = '\0', ConsoleModifiers modifiers = 0) =>
        new(
            character,
            key,
            modifiers.HasFlag(ConsoleModifiers.Shift),
            modifiers.HasFlag(ConsoleModifiers.Alt),
            modifiers.HasFlag(ConsoleModifiers.Control));

    /// <summary>A terminal whose keys are pressed one at a time and whose screen nobody reads.</summary>
    private sealed class Keyboard : IConsole
    {
        private readonly ConcurrentQueue<ConsoleKeyInfo> _pressed = new();
        private volatile bool _ahead;
        private readonly ConcurrentQueue<string> _written = new();

        /// <summary>What has been written to the terminal as plain strings.</summary>
        public string Shown => string.Concat(_written);

        public void Press(params ConsoleKeyInfo[] keys)
        {
            foreach (var key in keys)
            {
                _pressed.Enqueue(key);
            }
        }

        public void Type(string text) =>
            Press([.. text.Select(c => Key(c == ' ' ? ConsoleKey.Spacebar : ConsoleKey.A + (char.ToUpperInvariant(c) - 'A'), c))]);

        /// <summary>Presses keys before anything asks for them, as typing during a reply does.</summary>
        public void PressAhead(params ConsoleKeyInfo[] keys)
        {
            Press(keys);
            _ahead = true;
        }

        // Otherwise no key is waiting, since keys that arrive together are taken for pasted text.
        public bool KeyAvailable => _ahead && !_pressed.IsEmpty;

        public ConsoleKeyInfo ReadKey(bool intercept)
        {
            Assert.True(_pressed.TryDequeue(out var key), "The prompt wanted more keys than were pressed.");
            _ahead &= !_pressed.IsEmpty;
            return key;
        }

        public int CursorTop => 0;
        public int BufferWidth => 80;
        public int WindowHeight => 30;
        public int WindowTop => 0;
        public bool IsErrorRedirected => true;
        public bool CaptureControlC { get; set; }

        public event ConsoleCancelEventHandler CancelKeyPress
        {
            add { }
            remove { }
        }

        public void Write(string? value) => _written.Enqueue(value ?? "");
        public void WriteLine(string? value) => _written.Enqueue(value + "\n");
        public void WriteError(string? value) { }
        public void WriteErrorLine(string? value) { }
        public void Write(ReadOnlySpan<char> value) { }
        public void WriteLine(ReadOnlySpan<char> value) { }
        public void WriteError(ReadOnlySpan<char> value) { }
        public void WriteErrorLine(ReadOnlySpan<char> value) { }
        public void Clear() { }
        public void ShowCursor() { }
        public void HideCursor() { }
        public void InitVirtualTerminalProcessing() { }
    }
}
