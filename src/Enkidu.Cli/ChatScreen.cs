using Enkidu.Cli.Live;
using Spectre.Console;

namespace Enkidu.Cli;

/// <summary>
/// Everything a chat writes. Text is filtered here, so nothing a model or a provider sends can steer the terminal.
/// At a terminal the text goes above the live screen; elsewhere it goes to the writer, in color when that is a terminal.
/// </summary>
internal sealed class ChatScreen
{
    private static readonly Style Dim = new(decoration: Decoration.Dim);
    private static readonly Style Yellow = new(Color.Yellow);
    private static readonly Style Red = new(Color.Red);

    private readonly TextWriter? _output;
    private readonly IAnsiConsole? _styles;
    private readonly LiveScreen? _live;
    // The part of the reply that is not printed yet. A block of Markdown is printed once it is whole, and until then
    // the live screen shows it as it arrives.
    private string _block = "";
    private Last _last = Last.Nothing;

    // What the terminal can show in pictures, if it can show any.
    private readonly Graphics? _graphics;

    // Whether the banner has been shown, so that it is not shown again when a chat starts after the menu.
    private bool _greeted;

    private enum Last
    {
        Nothing,
        Reply,
        Other,
    }

    /// <param name="output">Where the text goes.</param>
    /// <param name="styles">The same place as a terminal that can show colors; null when the output is not one.</param>
    public ChatScreen(TextWriter output, IAnsiConsole? styles = null)
    {
        _output = output;
        _styles = styles;
    }

    /// <param name="live">The terminal's live screen, which the text is printed above.</param>
    public ChatScreen(LiveScreen live, Graphics? graphics = null)
    {
        _live = live;
        _graphics = graphics;
    }

    /// <summary>Whether the chat is on a live screen, which shows what is going on and a status.</summary>
    public bool IsLive => _live is not null;

    /// <summary>Offers what the box can complete to, as the text in it starts with a slash. Only on a live screen.</summary>
    public void UseCompleter(Func<string, IReadOnlyList<Suggestion>> completer)
    {
        if (_live is not null)
        {
            _live.Completer = completer;
        }
    }

    /// <summary>The mark that goes before a line saying what was done.</summary>
    public string DoneMark => _live?.Palette.Done ?? Palette.Plain.Done;

    /// <summary>Writes text without ending the line, such as a piece of a reply.</summary>
    public async Task WriteAsync(string text, CancellationToken cancellationToken)
    {
        if (_live is not null)
        {
            _block += TerminalText.Clean(text);
            Drain(final: false);
            _live.SetPending(_block.TrimStart('\n'));
            return;
        }

        await _output!.WriteAsync(TerminalText.Clean(text));
        await _output.FlushAsync(cancellationToken);
    }

    public Task LineAsync(string text = "")
    {
        if (_live is not null)
        {
            // A line that only ends the reply has nothing to add under it.
            var endsReply = text.Length == 0 && _block.Length > 0;
            EndReply();
            if (!endsReply && text.Length == 0)
            {
                _live.Commit("");
                _last = Last.Nothing;
            }
            else if (!endsReply)
            {
                Print(TerminalText.Clean(text).Replace("\t", "    "), markdown: false);
            }

            return Task.CompletedTask;
        }

        return _output!.WriteLineAsync(TerminalText.Clean(text));
    }

    /// <summary>What the user said, as it is shown when an earlier chat is read again.</summary>
    public Task UserAsync(string text)
    {
        if (_live is null)
        {
            return _output!.WriteLineAsync("> " + TerminalText.Clean(text));
        }

        EndReply();
        var bar = _live.Palette.Apply(_live.Palette.Accent, _live.Palette.Bar) + " ";
        foreach (var row in Cells.Wrap(TerminalText.Clean(text).Replace("\t", "    "), Columns - 2))
        {
            _live.Commit(bar + row);
        }

        _last = Last.Nothing;
        return Task.CompletedTask;
    }

    /// <summary>A reply that is already whole, as when an earlier chat is read again.</summary>
    public Task ReplyAsync(string text)
    {
        if (_live is null)
        {
            return LineAsync(text);
        }

        EndReply();
        _block = TerminalText.Clean(text).TrimEnd('\n') + "\n";
        EndReply();
        return Task.CompletedTask;
    }

    /// <summary>Starts a reply: nothing printed before it needs to be set apart from it.</summary>
    public void BeginReply() => _last = Last.Nothing;

    /// <summary>
    /// Prints what is left of the reply, whole or not. Called when the reply stops, or when anything else is to be
    /// printed under it.
    /// </summary>
    public void EndReply()
    {
        if (_live is null || _block.Length == 0)
        {
            return;
        }

        Drain(final: true);
        _live.SetPending("");
    }

    /// <summary>The banner that opens the screen, once: who this is, where it works and what to try. Only on a live screen.</summary>
    public void Welcome(string version, string folder)
    {
        if (_greeted)
        {
            return;
        }

        _greeted = true;
        var live = _live!;
        var banner = Banner.Render(Columns, live.Palette, version, folder, _graphics);
        if (banner.Picture is { } picture)
        {
            live.Commit(banner.Rows, picture);
        }
        else
        {
            foreach (var row in banner.Rows)
            {
                live.Commit(row);
            }
        }

        live.Commit("");
        _last = Last.Nothing;
    }

    /// <summary>One command of the list that /help gives, with its name where the eye finds it.</summary>
    public Task CommandAsync(string name, string description)
    {
        if (_live is null)
        {
            return LineAsync($"{name}  {description}");
        }

        EndReply();
        SetApart(Last.Other);
        var palette = _live.Palette;
        const int NameWidth = 10;
        var rows = Cells.Wrap(TerminalText.Clean(description), Math.Max(10, Columns - NameWidth - 1));
        for (var at = 0; at < rows.Count; at++)
        {
            var label = at == 0 ? palette.Apply(palette.Accent, name) + new string(' ', Math.Max(1, NameWidth - Cells.Width(name))) : new string(' ', NameWidth);
            _live.Commit(label + palette.Apply(palette.Faint, rows[at]));
        }

        return Task.CompletedTask;
    }

    /// <summary>Clears the window. Only on a live screen.</summary>
    public void Clear() => _live?.ClearScreen();

    /// <summary>Puts the text on the clipboard. False where there is no terminal to ask.</summary>
    public bool Copy(string text)
    {
        if (_live is null)
        {
            return false;
        }

        _live.Copy(text);
        return true;
    }

    /// <summary>The separator for a line of choices, such as the keys that answer a question.</summary>
    public string Dot => _live?.Palette.Dot ?? "-";

    /// <summary>
    /// What a question is about: a heading, and under it what would be done, one line at a time. A change to a file,
    /// which comes as a diff, has its removed and added lines colored and counted. Only on a live screen.
    /// </summary>
    /// <param name="head">What is asked, such as which tool wants approval.</param>
    /// <param name="body">The lines under it, already cleaned of what could hide the rest.</param>
    public void Panel(string head, IReadOnlyList<string> body)
    {
        var live = _live!;
        var palette = live.Palette;
        EndReply();
        SetApart(Last.Other);
        var diffAt = body.ToList().FindIndex(line => line.StartsWith("@@ ", StringComparison.Ordinal) && line.EndsWith(" @@", StringComparison.Ordinal));
        var added = diffAt < 0 ? 0 : body.Skip(diffAt + 1).Count(line => line.StartsWith("+ ", StringComparison.Ordinal));
        var removed = diffAt < 0 ? 0 : body.Skip(diffAt + 1).Count(line => line.StartsWith("- ", StringComparison.Ordinal));
        var counts = diffAt < 0 ? "" : $"  {palette.Apply(palette.Added, "+" + added)} {palette.Apply(palette.Removed, "-" + removed)}";
        var mark = palette.Apply(palette.Notice with { Bold = true }, palette.Unicode ? "●" : "?");
        foreach (var row in Cells.Wrap(TerminalText.Clean(head), Columns - 2).Take(1))
        {
            live.Commit($"{mark} {palette.Apply(palette.Bold, row)}{counts}");
        }

        var bar = palette.Apply(palette.Faint, palette.Quote) + " ";
        for (var at = 0; at < body.Count; at++)
        {
            var line = TerminalText.Clean(body[at]).Replace("\t", "    ");
            var look = diffAt < 0 || at < diffAt ? default
                : at == diffAt ? palette.Faint
                : line.StartsWith("+ ", StringComparison.Ordinal) ? palette.Added
                : line.StartsWith("- ", StringComparison.Ordinal) ? palette.Removed
                : palette.Faint;
            var rows = Cells.Wrap(line, Columns - 2);
            for (var row = 0; row < rows.Count; row++)
            {
                live.Commit(bar + palette.Apply(look, row == 0 ? rows[row] : "  " + rows[row].TrimStart()));
            }
        }
    }

    /// <summary>A line about how to use the chat.</summary>
    public Task HintAsync(string text) => StyledAsync(text, Dim, _live?.Palette.Faint);

    /// <summary>A line saying that something did not go as asked.</summary>
    public Task NoticeAsync(string text) => StyledAsync(text, Yellow, _live?.Palette.Notice);

    /// <summary>A line saying that something failed.</summary>
    public Task FailureAsync(string text) => StyledAsync(text, Red, _live?.Palette.Failure);

    /// <summary>Says what is going on, with a spinner and the time it takes; null says nothing is. Only on a live screen.</summary>
    public void Working(string? label) => _live?.SetActivity(label);

    /// <summary>The title of the terminal's window or tab. Only on a live screen.</summary>
    public void Title(string text) => _live?.SetTitle(text);

    /// <summary>The line under the box. Only on a live screen.</summary>
    public void Status(string text) => _live?.SetStatus(text);

    private Task StyledAsync(string text, Style style, Look? look)
    {
        if (_live is not null)
        {
            // What was being written ends where this line starts.
            EndReply();
            SetApart(Last.Other);
            foreach (var row in Cells.Wrap(TerminalText.Clean(text).Replace("\t", "    "), Columns))
            {
                _live.Commit(_live.Palette.Apply(look!.Value, row));
            }

            return Task.CompletedTask;
        }

        if (_styles is null)
        {
            return LineAsync(text);
        }

        // Given as text, so that brackets in it are not read as markup.
        _styles.Write(new Text(TerminalText.Clean(text) + "\n", style));
        return Task.CompletedTask;
    }

    private int Columns => Math.Max(10, _live!.Width);

    // Blocks that are whole are printed. A block ends at a blank line that is not inside a code fence, and after the
    // line that closes a fence. A blank line followed by an indented line is not the end of a block, since the line may
    // belong to a list item above it.
    private void Drain(bool final)
    {
        while (NextEnd(_block) is { } end && end > 0)
        {
            Print(_block[..end], markdown: true);
            _block = _block[end..];
        }

        if (final)
        {
            Print(_block, markdown: true);
            _block = "";
        }
    }

    private static int? NextEnd(string text)
    {
        char? fence = null;
        var fenceLength = 0;
        for (var start = 0; start < text.Length;)
        {
            var newline = text.IndexOf('\n', start);
            if (newline < 0)
            {
                return null;
            }

            var line = text[start..newline];
            var trimmed = line.Trim();
            if (fence is { } open)
            {
                if (trimmed.Length >= fenceLength && trimmed.All(c => c == open))
                {
                    return newline + 1;
                }
            }
            else if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                fence = trimmed[0];
                fenceLength = trimmed.TakeWhile(c => c == trimmed[0]).Count();
            }
            else if (line.Trim().Length == 0 && text[..start].Trim().Length > 0)
            {
                var next = newline + 1;
                while (next < text.Length && text[next] == '\n')
                {
                    next++;
                }

                // Nothing has arrived yet to say what follows the blank line.
                if (next >= text.Length)
                {
                    return null;
                }

                if (text[next] is not (' ' or '\t'))
                {
                    return next;
                }
            }

            start = newline + 1;
        }

        return null;
    }

    // A reply and what is printed beside it, such as a hint, are set apart by a blank row, and so are two blocks of a reply.
    private void SetApart(Last kind)
    {
        if (_last != Last.Nothing && (_last != kind || kind == Last.Reply))
        {
            _live!.Commit("");
        }

        _last = kind;
    }

    private void Print(string text, bool markdown)
    {
        var rows = markdown
            ? MarkdownView.Render(text, Columns, _live!.Palette)
            : Cells.Wrap(text, Columns);
        if (rows.Count == 0)
        {
            return;
        }

        SetApart(markdown ? Last.Reply : Last.Other);
        foreach (var row in rows)
        {
            _live!.Commit(row);
        }
    }
}
