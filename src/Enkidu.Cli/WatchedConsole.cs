using System.Text;
using PrettyPrompt.Consoles;

namespace Enkidu.Cli;

/// <summary>
/// A terminal whose keys can be looked through for Esc while no prompt is reading them. The other keys found are
/// kept for the next prompt, as if they had never been looked at.
/// </summary>
internal sealed class WatchedConsole(IConsole terminal) : IConsole
{
    private readonly Queue<ConsoleKeyInfo> _kept = new();

    /// <summary>Takes the keys pressed so far, and says whether Esc was one of them.</summary>
    public bool TakeEscape()
    {
        var escaped = false;
        while (terminal.KeyAvailable)
        {
            var key = terminal.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Escape)
            {
                escaped = true;
            }
            else
            {
                _kept.Enqueue(key);
            }
        }

        return escaped;
    }

    /// <summary>The next key pressed since the keys were last looked through; null when there is none.</summary>
    public ConsoleKeyInfo? TakeNewKey() => terminal.KeyAvailable ? terminal.ReadKey(intercept: true) : null;

    public bool KeyAvailable => _kept.Count > 0 || terminal.KeyAvailable;

    public ConsoleKeyInfo ReadKey(bool intercept) => _kept.TryDequeue(out var key) ? key : terminal.ReadKey(intercept);

    // Everything else is the terminal's own, including the members that have a default.
    public int CursorTop => terminal.CursorTop;

    public int BufferWidth => terminal.BufferWidth;

    public int WindowHeight => terminal.WindowHeight;

    public int WindowTop => terminal.WindowTop;

    public bool IsErrorRedirected => terminal.IsErrorRedirected;

    public bool CaptureControlC
    {
        get => terminal.CaptureControlC;
        set => terminal.CaptureControlC = value;
    }

    public event ConsoleCancelEventHandler CancelKeyPress
    {
        add => terminal.CancelKeyPress += value;
        remove => terminal.CancelKeyPress -= value;
    }

    public void Write(string? value) => terminal.Write(value);

    public void Write(ReadOnlySpan<char> value) => terminal.Write(value);

    public void Write(StringBuilder value, bool hideCursor) => terminal.Write(value, hideCursor);

    public void WriteLine(string? value) => terminal.WriteLine(value);

    public void WriteLine(ReadOnlySpan<char> value) => terminal.WriteLine(value);

    public void WriteLine(StringBuilder value, bool hideCursor) => terminal.WriteLine(value, hideCursor);

    public void WriteError(string? value) => terminal.WriteError(value);

    public void WriteError(ReadOnlySpan<char> value) => terminal.WriteError(value);

    public void WriteError(StringBuilder value, bool hideCursor) => terminal.WriteError(value, hideCursor);

    public void WriteErrorLine(string? value) => terminal.WriteErrorLine(value);

    public void WriteErrorLine(ReadOnlySpan<char> value) => terminal.WriteErrorLine(value);

    public void WriteErrorLine(StringBuilder value, bool hideCursor) => terminal.WriteErrorLine(value, hideCursor);

    public void Clear() => terminal.Clear();

    public void ShowCursor() => terminal.ShowCursor();

    public void HideCursor() => terminal.HideCursor();

    public void InitVirtualTerminalProcessing() => terminal.InitVirtualTerminalProcessing();

    public void SetNewlineAutoReturn(bool enabled) => terminal.SetNewlineAutoReturn(enabled);

    public void SetModifyOtherKeys(bool enabled) => terminal.SetModifyOtherKeys(enabled);
}
