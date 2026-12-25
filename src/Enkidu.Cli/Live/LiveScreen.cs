using System.Text;

namespace Enkidu.Cli.Live;

/// <summary>
/// The bottom of the terminal, redrawn in place: the reply being written, a line saying what is going on, the box
/// the next message is typed in, and a status line. Whatever is finished is printed above it as ordinary lines, so
/// the terminal's own scrollback and selection keep working. Typing works the whole time; a message typed while a
/// reply arrives waits and is sent when the reply is over.
/// </summary>
internal sealed class LiveScreen : IAsyncDisposable
{
    private const string SyncStart = "\u001b[?2026h";

    private const string SyncEnd = "\u001b[?2026l";

    private const string HideCursor = "\u001b[?25l";

    private const string ShowCursor = "\u001b[?25h";

    private const int MostQueuedShown = 3;

    private const int MostSuggestionsShown = 6;

    private static readonly TimeSpan BetweenTicks = TimeSpan.FromMilliseconds(15);

    private enum Mode
    {
        Typing,
        Answering,
        Picking,
    }

    private readonly object _gate = new();
    private readonly ITerminal _terminal;
    private readonly TimeProvider _time;
    private readonly InputBox _typing = new();
    private readonly InputBox _answer = new();
    private readonly List<string> _commits = [];

    // Pictures to put over rows of the next commit, found by the row's place in that commit.
    private readonly List<Overlay> _overlays = [];
    private readonly Queue<string> _submitted = new();
    private readonly CancellationTokenSource _stop = new();
    private Task _pump = Task.CompletedTask;
    private Mode _mode = Mode.Typing;
    private TaskCompletionSource<ChatEntry?>? _reader;
    private TaskCompletionSource<string?>? _answering;
    private CancellationTokenSource? _entry;
    private Picker? _picker;
    private List<Suggestion> _suggestions = [];
    private int _suggested;
    private string _suggestedFor = "";
    private bool _suggestionsHidden;
    private string _pending = "";
    private string? _activity;
    // A timestamp, not a time: the clock can be set back, and what has passed must not go below nothing.
    private long _activityStart;
    private string _status = "";
    private string _title = "";
    private bool _dirty = true;
    private bool _closed;
    private bool _disposed;
    private bool _handling;
    private int _caretRow;
    private int _drawnWidth;
    private int _drawnHeight;
    private long _drawnTick = -1;

    public LiveScreen(ITerminal terminal, Palette palette, TimeProvider? time = null)
    {
        _terminal = terminal;
        Palette = palette;
        _time = time ?? TimeProvider.System;
        _drawnWidth = terminal.Width;
        _drawnHeight = terminal.Height;
    }

    public Palette Palette { get; }

    /// <summary>
    /// Offers what the first line of the box could be completed to, given its text; set by the chat, and left null
    /// where there is nothing to offer.
    /// </summary>
    public Func<string, IReadOnlyList<Suggestion>>? Completer { get; set; }

    /// <summary>How many cells a line can use.</summary>
    public int Width => _terminal.Width;

    /// <summary>Starts reading keys and drawing in the background.</summary>
    public void Start() => _pump = PumpAsync(_stop.Token);

    /// <summary>Prints a finished line above the live part.</summary>
    public void Commit(string row)
    {
        lock (_gate)
        {
            _commits.Add(row);
            _dirty = true;
        }
    }

    /// <summary>
    /// Prints finished lines above the live part, and puts a picture over some of them once they are on the screen. The
    /// picture is a sequence that draws from the corner of a cell, and <paramref name="overlay"/> says which cell: its row
    /// is counted among these lines.
    /// </summary>
    public void Commit(IReadOnlyList<string> rows, Overlay overlay)
    {
        lock (_gate)
        {
            _overlays.Add(overlay with { Row = _commits.Count + overlay.Row });
            _commits.AddRange(rows);
            _dirty = true;
        }
    }

    /// <summary>The unfinished end of the reply, shown above the live part until it is finished.</summary>
    public void SetPending(string text)
    {
        lock (_gate)
        {
            _pending = text;
            _dirty = true;
        }
    }

    /// <summary>What is going on, with a spinner and the time it has taken; null when nothing is.</summary>
    public void SetActivity(string? label)
    {
        lock (_gate)
        {
            if (label is not null && _activity is null)
            {
                _activityStart = _time.GetTimestamp();
            }

            _activity = label;
            _dirty = true;
        }
    }

    public void SetStatus(string text)
    {
        lock (_gate)
        {
            _status = text;
            _dirty = true;
        }
    }

    /// <summary>Clears what is on show, and draws the live part again at the top.</summary>
    public void ClearScreen()
    {
        lock (_gate)
        {
            ClearCore();
        }
    }

    private void ClearCore()
    {
        _terminal.Write("\u001b[2J\u001b[H");
        _caretRow = 0;
        _dirty = true;
    }

    /// <summary>Puts the text on the clipboard of the computer the terminal is on, by the sequence terminals take for it.</summary>
    public void Copy(string text)
    {
        lock (_gate)
        {
            _terminal.Write($"\u001b]52;c;{Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text))}\u0007");
        }
    }

    /// <summary>The title of the terminal window or tab. Left alone on a terminal that shows no colors and no Unicode.</summary>
    public void SetTitle(string title)
    {
        var clean = new string([.. title.Where(c => !char.IsControl(c))]);
        lock (_gate)
        {
            if (clean == _title || !(Palette.Colored || Palette.Unicode))
            {
                return;
            }

            _title = clean;
            _terminal.Write($"\u001b]0;{clean}\u0007");
        }
    }

    /// <summary>
    /// The next message. Ends with null on Ctrl+D or Ctrl+C with nothing typed. The message is printed above the box
    /// when it is handed over, and the entry's token is cancelled if the user asks for it to be given up.
    /// </summary>
    public Task<ChatEntry?> ReadAsync(CancellationToken cancellationToken)
    {
        TaskCompletionSource<ChatEntry?> reader;
        lock (_gate)
        {
            if (_closed)
            {
                return Task.FromResult<ChatEntry?>(null);
            }

            reader = _reader = new TaskCompletionSource<ChatEntry?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _handling = false;
            Deliver();
        }

        cancellationToken.Register(() =>
        {
            lock (_gate)
            {
                if (_reader == reader)
                {
                    _reader = null;
                }
            }

            reader.TrySetCanceled(cancellationToken);
        });
        return reader.Task;
    }

    /// <summary>
    /// Reads an answer to a question put about the latest message. What was typed before the question stays in the box
    /// for later, so that typing ahead never answers; the answer is typed in a box of its own. Esc gives the message
    /// up, as it does while a reply arrives, and the reading goes on until it is cancelled.
    /// </summary>
    public async Task<string?> AnswerAsync(CancellationToken cancellationToken)
    {
        var answering = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _answer.Clear();
            _answering = answering;
            _mode = Mode.Answering;
            _dirty = true;
        }

        using var registration = cancellationToken.Register(() => answering.TrySetCanceled(cancellationToken));
        try
        {
            return await answering.Task;
        }
        finally
        {
            lock (_gate)
            {
                _answering = null;
                _mode = Mode.Typing;
                _answer.Clear();
                _dirty = true;
            }
        }
    }

    /// <summary>
    /// Picks one of the labels with the arrow keys, narrowing them by typing, and returns its index; -1 when the user
    /// gives up. The keys are the picker's alone while it is shown.
    /// </summary>
    public async Task<int> ChooseAsync(string title, IReadOnlyList<string> labels, CancellationToken cancellationToken)
    {
        var picker = new Picker(title, labels);
        lock (_gate)
        {
            _picker = picker;
            _mode = Mode.Picking;
            _dirty = true;
        }

        using var registration = cancellationToken.Register(() => picker.Done.TrySetCanceled(cancellationToken));
        try
        {
            return await picker.Done.Task;
        }
        finally
        {
            lock (_gate)
            {
                _picker = null;
                _mode = Mode.Typing;
                _dirty = true;
            }
        }
    }

    /// <summary>Takes the keys pressed so far.</summary>
    public void ProcessKeys()
    {
        lock (_gate)
        {
            while (_terminal.KeyAvailable)
            {
                var key = _terminal.ReadKey();
                // Keys that arrive together are taken for pasted text, in which a line break is part of the text.
                HandleKey(key, pasting: _terminal.KeyAvailable);
            }
        }
    }

    /// <summary>Draws what has changed since it was last drawn.</summary>
    public void Flush()
    {
        lock (_gate)
        {
            if (_terminal.Width != _drawnWidth || _terminal.Height != _drawnHeight || (_activity is not null && Tick() != _drawnTick))
            {
                _dirty = true;
            }

            if (_dirty)
            {
                Draw(final: false);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _stop.CancelAsync();
        await _pump;
        lock (_gate)
        {
            _closed = true;
            _reader?.TrySetResult(null);
            Draw(final: true);
        }

        _stop.Dispose();
        _entry?.Dispose();
    }

    private async Task PumpAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(BetweenTicks, _time);
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                ProcessKeys();
                Flush();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    // ##### Keys #####

    private void HandleKey(ConsoleKeyInfo key, bool pasting)
    {
        _dirty = true;
        if (_mode == Mode.Picking)
        {
            HandlePickerKey(key);
            return;
        }

        var box = _mode == Mode.Answering ? _answer : _typing;
        var control = key.Modifiers.HasFlag(ConsoleModifiers.Control);
        var alt = key.Modifiers.HasFlag(ConsoleModifiers.Alt);
        var width = Math.Max(8, _terminal.Width - 2);
        if (box == _typing && _suggestions.Count > 0 && HandleSuggestionKey(key, pasting))
        {
            RefreshSuggestions();
            return;
        }

        HandleEditingKey(key, box, pasting, control, alt, width);
        RefreshSuggestions();
    }

    // Whether the key was for the list of suggestions.
    private bool HandleSuggestionKey(ConsoleKeyInfo key, bool pasting)
    {
        switch (key.Key)
        {
            case ConsoleKey.UpArrow:
                _suggested = (_suggested + _suggestions.Count - 1) % _suggestions.Count;
                return true;
            case ConsoleKey.DownArrow:
                _suggested = (_suggested + 1) % _suggestions.Count;
                return true;
            case ConsoleKey.Tab when !pasting:
                Accept();
                return true;
            case ConsoleKey.Enter when !pasting && key.KeyChar != '\n' && !key.Modifiers.HasFlag(ConsoleModifiers.Shift) && !key.Modifiers.HasFlag(ConsoleModifiers.Alt):
                // Enter finishes the word being typed, and only sends it once it is a whole one.
                if (_typing.Text == _suggestions[_suggested].Replacement.TrimEnd())
                {
                    return false;
                }

                Accept();
                return true;
            case ConsoleKey.Escape:
                _suggestionsHidden = true;
                return true;
            default:
                return false;
        }
    }

    private void Accept()
    {
        var chosen = _suggestions[_suggested].Replacement;
        _typing.Clear();
        _typing.Insert(chosen);
    }

    private void RefreshSuggestions()
    {
        var text = _typing.Text;
        if (text != _suggestedFor)
        {
            _suggestedFor = text;
            _suggestionsHidden = false;
            _suggested = 0;
        }

        if (_mode != Mode.Typing || Completer is null || _suggestionsHidden || !text.StartsWith('/') || text.Contains('\n') || _typing.Caret != text.Length)
        {
            _suggestions = [];
            return;
        }

        _suggestions = [.. Completer(text)];
        // A command typed out in full has nothing left to complete.
        if (_suggestions is [var only] && only.Replacement.TrimEnd() == text)
        {
            _suggestions = [];
        }

        _suggested = Math.Clamp(_suggested, 0, Math.Max(0, _suggestions.Count - 1));
    }

    private void HandleEditingKey(ConsoleKeyInfo key, InputBox box, bool pasting, bool control, bool alt, int width)
    {
        switch (key.Key)
        {
            case ConsoleKey.Enter when key.KeyChar == '\n' || key.Modifiers.HasFlag(ConsoleModifiers.Shift) || alt || pasting:
                box.Insert("\n");
                return;
            case ConsoleKey.Enter:
                Submit(box);
                return;
            case ConsoleKey.Escape:
                Interrupt();
                return;
            case ConsoleKey.Backspace:
                if (control)
                {
                    box.DeleteWordBack();
                }
                else
                {
                    box.Backspace();
                }

                return;
            case ConsoleKey.Delete:
                box.Delete();
                return;
            case ConsoleKey.LeftArrow:
                if (control || alt)
                {
                    box.WordLeft();
                }
                else
                {
                    box.Left();
                }

                return;
            case ConsoleKey.RightArrow:
                if (control || alt)
                {
                    box.WordRight();
                }
                else
                {
                    box.Right();
                }

                return;
            case ConsoleKey.Home:
                box.LineStart();
                return;
            case ConsoleKey.End:
                box.LineEnd();
                return;
            case ConsoleKey.UpArrow:
                if (!box.MoveVertically(-1, width) && box == _typing)
                {
                    box.Recall(older: true);
                }

                return;
            case ConsoleKey.DownArrow:
                if (!box.MoveVertically(1, width) && box == _typing)
                {
                    box.Recall(older: false);
                }

                return;
            case ConsoleKey.Tab when pasting:
                box.Insert("\t");
                return;
        }

        if (control && !alt)
        {
            HandleControl(key, box);
            return;
        }

        if (!char.IsControl(key.KeyChar))
        {
            box.Insert(key.KeyChar.ToString());
        }
    }

    private void HandleControl(ConsoleKeyInfo key, InputBox box)
    {
        switch (key.Key)
        {
            case ConsoleKey.A:
                box.LineStart();
                break;
            case ConsoleKey.E:
                box.LineEnd();
                break;
            case ConsoleKey.B:
                box.Left();
                break;
            case ConsoleKey.F:
                box.Right();
                break;
            case ConsoleKey.W:
                box.DeleteWordBack();
                break;
            case ConsoleKey.U:
                box.DeleteToLineStart();
                break;
            case ConsoleKey.K:
                box.DeleteToLineEnd();
                break;
            case ConsoleKey.J:
                box.Insert("\n");
                break;
            case ConsoleKey.L:
                ClearCore();
                break;
            case ConsoleKey.C:
                if (Busy || _mode == Mode.Answering)
                {
                    Interrupt();
                }
                else if (!box.IsEmpty)
                {
                    box.Clear();
                }
                else
                {
                    Close();
                }

                break;
            case ConsoleKey.D:
                if (box.IsEmpty && !Busy && _mode == Mode.Typing)
                {
                    Close();
                }
                else
                {
                    box.Delete();
                }

                break;
        }
    }

    private void HandlePickerKey(ConsoleKeyInfo key)
    {
        var picker = _picker!;
        if (key.Key == ConsoleKey.Escape || (key.Key == ConsoleKey.C && key.Modifiers.HasFlag(ConsoleModifiers.Control)))
        {
            picker.Done.TrySetResult(-1);
        }
        else if (key.Key == ConsoleKey.Enter)
        {
            if (picker.Selected is { } chosen)
            {
                picker.Done.TrySetResult(chosen);
            }
        }
        else if (key.Key is ConsoleKey.UpArrow)
        {
            picker.Move(-1);
        }
        else if (key.Key is ConsoleKey.DownArrow)
        {
            picker.Move(1);
        }
        else if (key.Key is ConsoleKey.PageUp)
        {
            picker.Move(-Picker.Rows);
        }
        else if (key.Key is ConsoleKey.PageDown)
        {
            picker.Move(Picker.Rows);
        }
        else if (key.Key == ConsoleKey.Backspace)
        {
            picker.Narrow(removing: true, "");
        }
        else if (!char.IsControl(key.KeyChar))
        {
            picker.Narrow(removing: false, key.KeyChar.ToString());
        }
    }

    // Whether a message is being dealt with: one was handed over and the chat has not asked for the next.
    private bool Busy => _handling && !_closed;

    private void Submit(InputBox box)
    {
        if (_mode == Mode.Answering)
        {
            _answering?.TrySetResult(box.Submit());
            return;
        }

        // A backslash at the end of a line, as in a shell, continues the message on the next one.
        if (box.Text[..box.Caret].EndsWith('\\') && (box.Caret == box.Text.Length || box.Text[box.Caret] == '\n'))
        {
            box.Backspace();
            box.Insert("\n");
            return;
        }

        var text = box.Submit();
        if (text.Length > 0)
        {
            _submitted.Enqueue(text);
            Deliver();
        }
    }

    // Asks for the message being dealt with to be given up.
    private void Interrupt()
    {
        if (Busy || _mode == Mode.Answering)
        {
            _entry?.Cancel();
        }
    }

    private void Close()
    {
        _closed = true;
        _reader?.TrySetResult(null);
        _reader = null;
    }

    // Hands the oldest waiting message to the chat, if it is ready for one.
    private void Deliver()
    {
        if (_reader is null || !_submitted.TryDequeue(out var text))
        {
            return;
        }

        var reader = _reader;
        _reader = null;
        _handling = true;
        _entry?.Dispose();
        _entry = new CancellationTokenSource();
        _commits.Add("");
        var rows = Cells.Wrap(text.Replace("\t", "    "), Math.Max(8, _terminal.Width - 2));
        _commits.AddRange(rows.Select(row => Palette.Apply(Palette.Accent, Palette.Bar) + " " + row));
        _dirty = true;
        reader.TrySetResult(new ChatEntry(text, _entry.Token));
    }

    // ##### Drawing #####

    // The tenths of a second the activity has gone on for, which is what turns the spinner and the clock.
    private long Tick() => (long)(_time.GetElapsedTime(_activityStart).TotalMilliseconds / 100);

    private int Frame() => (int)(Tick() % Palette.Spinner.Length);

    // Takes the live part away from where it was drawn, prints what is finished, and draws the live part again.
    private void Draw(bool final)
    {
        var width = _terminal.Width;
        var height = _terminal.Height;
        List<string> live = [];
        var caretRow = 0;
        var caretColumn = 0;
        if (!final)
        {
            live = BuildLive(width, height, out var position);
            (caretRow, caretColumn) = position;
        }

        var frame = new StringBuilder(SyncStart).Append(HideCursor);
        if (_caretRow > 0)
        {
            frame.Append("\u001b[").Append(_caretRow).Append('A');
        }

        frame.Append("\r\u001b[J");
        foreach (var row in _commits)
        {
            frame.Append(row).Append("\r\n");
        }

        var printed = _commits.Count;
        _commits.Clear();
        frame.Append(string.Join("\r\n", live));
        if (live.Count > 0)
        {
            var up = live.Count - 1 - caretRow;
            if (up > 0)
            {
                frame.Append("\u001b[").Append(up).Append('A');
            }

            frame.Append('\r');
            if (caretColumn > 0)
            {
                frame.Append("\u001b[").Append(caretColumn).Append('C');
            }
        }

        // The cursor is now at the caret, which is the printed lines and then some of the live ones below the first line
        // printed. A picture is drawn from where its cell is, and the cursor then goes back.
        foreach (var overlay in _overlays)
        {
            var up = printed + caretRow - overlay.Row;
            if (up <= 0 || up >= height)
            {
                continue;
            }

            frame.Append("\u001b7\u001b[").Append(up).Append("A\r");
            if (overlay.Column > 0)
            {
                frame.Append("\u001b[").Append(overlay.Column).Append('C');
            }

            frame.Append(overlay.Sequence).Append("\u001b8");
        }

        _overlays.Clear();
        frame.Append(ShowCursor).Append(SyncEnd);
        _terminal.Write(frame.ToString());
        _caretRow = caretRow;
        _drawnWidth = width;
        _drawnHeight = height;
        _drawnTick = _activity is null ? -1 : Tick();
        _dirty = false;
    }

    // The rows of the live part, top to bottom, and where the caret is among them.
    private List<string> BuildLive(int width, int height, out (int Row, int Column) caret)
    {
        var rule = Palette.Apply(Palette.Faint, string.Concat(Enumerable.Repeat(Palette.Rule, width)));
        var below = new List<string> { rule };
        var caretRow = 1;
        var caretColumn = 0;
        var room = Math.Max(1, height - 1);
        var suggestionRows = _mode == Mode.Typing ? SuggestionRows(width, room) : [];
        switch (_mode)
        {
            case Mode.Picking:
                var shown = _picker!.Draw(Palette, width, Math.Max(3, room - 6));
                below.AddRange(shown.Rows);
                (caretRow, caretColumn) = (1 + shown.CaretRow, shown.CaretColumn);
                break;
            default:
                var box = _mode == Mode.Answering ? _answer : _typing;
                var mark = _mode == Mode.Answering ? Palette.Apply(Palette.Notice, "?") : Palette.Apply(Palette.AccentBold, Palette.Prompt);
                var layout = box.LayOut(Math.Max(8, width - 2));
                var rowsLeft = Math.Max(1, room - 4 - (_activity is null ? 0 : 1) - suggestionRows.Count);
                var first = Math.Max(0, layout.CaretRow - rowsLeft + 1);
                for (var at = first; at < Math.Min(layout.Rows.Count, first + rowsLeft); at++)
                {
                    below.Add((at == 0 ? mark : " ") + " " + layout.Rows[at].Shown);
                }

                if (box.IsEmpty && _mode == Mode.Typing)
                {
                    below[1] += Palette.Apply(Palette.Faint, Cells.Truncate("Message Enkidu, or type / for commands", Math.Max(0, width - 2)));
                }

                caretRow = 1 + layout.CaretRow - first;
                caretColumn = 2 + layout.CaretColumn;
                break;
        }

        below.Add(rule);
        below.AddRange(suggestionRows);
        if (_status.Length > 0)
        {
            below.Add(Palette.Apply(Palette.Faint, " " + Cells.Truncate(_status, width - 2)));
        }

        var above = new List<string>();
        foreach (var queued in _submitted.Take(MostQueuedShown))
        {
            above.Add(Palette.Apply(Palette.Faint, " " + Cells.Truncate("queued " + Palette.Dot + " " + queued.ReplaceLineEndings(" "), width - 2)));
        }

        if (_submitted.Count > MostQueuedShown)
        {
            above.Add(Palette.Apply(Palette.Faint, $" queued {Palette.Dot} and {_submitted.Count - MostQueuedShown} more"));
        }

        if (_activity is { } label)
        {
            var spinner = Palette.Apply(Palette.Accent, Palette.Spinner[Frame()]);
            var text = $"{label}… ({Elapsed(_time.GetElapsedTime(_activityStart))} {Palette.Dot} Esc to stop)";
            above.Add(" " + spinner + " " + Palette.Apply(Palette.Faint, Cells.Truncate(text, width - 4)));
        }

        var live = new List<string>();
        var pendingRoom = Math.Max(0, Math.Min(Math.Max(1, height / 3), room - below.Count - above.Count));
        if (_pending.Length > 0 && pendingRoom > 0)
        {
            live.AddRange(Cells.Wrap(_pending, width).TakeLast(pendingRoom));
        }

        live.AddRange(above);
        caret = (live.Count + caretRow, caretColumn);
        live.AddRange(below);
        return live;
    }

    // The list of what the text could be completed to, with the chosen one marked. It leaves room for the box.
    private List<string> SuggestionRows(int width, int room)
    {
        var most = Math.Min(MostSuggestionsShown, room - 9);
        if (_suggestions.Count == 0 || most < 1)
        {
            return [];
        }

        most = Math.Min(most, _suggestions.Count);
        var first = Math.Clamp(_suggested - (most / 2), 0, _suggestions.Count - most);
        var shown = _suggestions.Skip(first).Take(most).ToList();
        var labelWidth = Math.Min(shown.Max(item => Cells.Width(item.Label)), Math.Max(8, width / 2));
        var rows = new List<string>();
        foreach (var item in shown)
        {
            var chosen = item == _suggestions[_suggested];
            var label = Cells.Truncate(item.Label, labelWidth);
            var padded = label + new string(' ', labelWidth - Cells.Width(label));
            var description = Cells.Truncate(item.Description.ReplaceLineEndings(" "), Math.Max(0, width - labelWidth - 4));
            rows.Add(" " + (chosen ? Palette.Apply(Palette.AccentBold, padded) : padded) + "  " + Palette.Apply(Palette.Faint, description));
        }

        rows.Add(Palette.Apply(Palette.Faint, Cells.Truncate($" Tab completes {Palette.Dot} Up and Down choose {Palette.Dot} Esc closes", width)));
        return rows;
    }

    private static string Elapsed(TimeSpan time) =>
        time.TotalSeconds < 60 ? $"{(int)time.TotalSeconds}s" : $"{(int)time.TotalMinutes}m {time.Seconds:00}s";
}

/// <summary>A list to choose from, narrowed by what is typed.</summary>
internal sealed class Picker
{
    public const int Rows = 8;

    private readonly string _title;
    private readonly IReadOnlyList<string> _labels;
    private readonly StringBuilder _typed = new();
    private List<int> _matches;
    private int _at;

    public Picker(string title, IReadOnlyList<string> labels)
    {
        _title = title;
        _labels = labels;
        _matches = [.. Enumerable.Range(0, labels.Count)];
    }

    public TaskCompletionSource<int> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The index in the full list of the label chosen now; null when nothing matches.</summary>
    public int? Selected => _matches.Count == 0 ? null : _matches[_at];

    public void Move(int by) => _at = _matches.Count == 0 ? 0 : Math.Clamp(_at + by, 0, _matches.Count - 1);

    public void Narrow(bool removing, string text)
    {
        if (removing)
        {
            if (_typed.Length > 0)
            {
                _typed.Length--;
            }
        }
        else
        {
            _typed.Append(text);
        }

        var words = _typed.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        _matches =
        [
            .. Enumerable.Range(0, _labels.Count)
                .Where(index => words.All(word => _labels[index].Contains(word, StringComparison.OrdinalIgnoreCase))),
        ];
        _at = 0;
    }

    /// <summary>The rows to show below the top rule, and where the caret goes among them.</summary>
    public (List<string> Rows, int CaretRow, int CaretColumn) Draw(Palette palette, int width, int most)
    {
        var rows = new List<string> { " " + palette.Apply(palette.AccentBold, Cells.Truncate(_title, width - 2)) };
        var typed = _typed.ToString();
        rows.Add(" " + palette.Apply(palette.Faint, "search ") + typed);
        var caretColumn = 1 + 7 + Cells.Width(typed);
        var visible = Math.Max(1, Math.Min(Rows, most));
        var first = Math.Clamp(_at - (visible / 2), 0, Math.Max(0, _matches.Count - visible));
        for (var at = first; at < Math.Min(_matches.Count, first + visible); at++)
        {
            var label = Cells.Truncate(_labels[_matches[at]].ReplaceLineEndings(" "), width - 4);
            rows.Add(at == _at
                ? " " + palette.Apply(palette.AccentBold, palette.Prompt + " " + label)
                : "   " + label);
        }

        rows.Add(palette.Apply(palette.Faint, _matches.Count == 0 ? "  nothing matches" : $"  {_matches.Count} of {_labels.Count}  {palette.Dot}  Enter chooses  {palette.Dot}  Esc leaves"));
        return (rows, 1, caretColumn);
    }
}

/// <summary>A picture to show over a line that was printed: where its top left corner is, and the sequence that draws it.</summary>
/// <param name="Row">A line, counted from the first of the lines printed together.</param>
/// <param name="Column">How many cells in from the left of the window.</param>
internal readonly record struct Overlay(int Row, int Column, string Sequence);
