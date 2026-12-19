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
    // The end of the reply that is not a whole row yet, shown by the live screen until it is.
    private string _partial = "";

    /// <param name="output">Where the text goes.</param>
    /// <param name="styles">The same place as a terminal that can show colors; null when the output is not one.</param>
    public ChatScreen(TextWriter output, IAnsiConsole? styles = null)
    {
        _output = output;
        _styles = styles;
    }

    /// <param name="live">The terminal's live screen, which the text is printed above.</param>
    public ChatScreen(LiveScreen live) => _live = live;

    /// <summary>Whether the chat is on a live screen, which shows what is going on and a status.</summary>
    public bool IsLive => _live is not null;

    /// <summary>The mark that goes before a line saying what was done.</summary>
    public string DoneMark => _live?.Palette.Done ?? Palette.Plain.Done;

    /// <summary>Writes text without ending the line, such as a piece of a reply.</summary>
    public async Task WriteAsync(string text, CancellationToken cancellationToken)
    {
        if (_live is not null)
        {
            Append(TerminalText.Clean(text));
            return;
        }

        await _output!.WriteAsync(TerminalText.Clean(text));
        await _output.FlushAsync(cancellationToken);
    }

    public Task LineAsync(string text = "")
    {
        if (_live is not null)
        {
            Append(TerminalText.Clean(text) + "\n");
            return Task.CompletedTask;
        }

        return _output!.WriteLineAsync(TerminalText.Clean(text));
    }

    /// <summary>A line about how to use the chat.</summary>
    public Task HintAsync(string text) => StyledAsync(text, Dim, _live?.Palette.Faint);

    /// <summary>A line saying that something did not go as asked.</summary>
    public Task NoticeAsync(string text) => StyledAsync(text, Yellow, _live?.Palette.Notice);

    /// <summary>A line saying that something failed.</summary>
    public Task FailureAsync(string text) => StyledAsync(text, Red, _live?.Palette.Failure);

    /// <summary>Says what is going on, with a spinner and the time it takes; null says nothing is. Only on a live screen.</summary>
    public void Working(string? label) => _live?.SetActivity(label);

    /// <summary>The line under the box. Only on a live screen.</summary>
    public void Status(string text) => _live?.SetStatus(text);

    private Task StyledAsync(string text, Style style, Look? look)
    {
        if (_live is not null)
        {
            // What was being written ends where this line starts.
            EndPartial();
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

    // Whole lines are printed as they are finished, and so are the rows of a long line that have no more room to grow;
    // the last row is shown as the end of the reply until it is finished too.
    private void Append(string text)
    {
        _partial += text.Replace("\t", "    ");
        var lines = _partial.Split('\n');
        for (var at = 0; at < lines.Length - 1; at++)
        {
            Print(lines[at]);
        }

        var rows = Cells.Wrap(lines[^1], Columns);
        for (var at = 0; at < rows.Count - 1; at++)
        {
            _live!.Commit(rows[at]);
        }

        _partial = rows[^1];
        _live!.SetPending(_partial);
    }

    private void EndPartial()
    {
        if (_partial.Length > 0)
        {
            Print(_partial);
            _partial = "";
            _live!.SetPending("");
        }
    }

    private void Print(string line)
    {
        foreach (var row in Cells.Wrap(line, Columns))
        {
            _live!.Commit(row);
        }
    }
}
