using System.Globalization;
using System.Text;

namespace Enkidu.Cli.Live;

/// <summary>
/// What is being typed: text with a caret, edited by the keys of a line editor, and recalled from what was sent
/// earlier in this run. It knows nothing of the terminal beyond how wide a row is.
/// </summary>
internal sealed class InputBox
{
    private const int MostRemembered = 200;

    private const string TabAsSpaces = "    ";

    private readonly List<string> _sent = [];
    // Where in the sent messages the recall has got to; -1 while the text is the user's own.
    private int _recalled = -1;
    private string _draft = "";

    public string Text { get; private set; } = "";

    /// <summary>A position in <see cref="Text"/>, between two characters as the user sees them.</summary>
    public int Caret { get; private set; }

    public bool IsEmpty => Text.Length == 0;

    /// <summary>The text as typed or pasted: line breaks become line feeds and control characters go, tabs excepted.</summary>
    public void Insert(string text)
    {
        var clean = new StringBuilder(text.Length);
        for (var at = 0; at < text.Length; at++)
        {
            var c = text[at];
            if (c == '\r')
            {
                clean.Append('\n');
                if (at + 1 < text.Length && text[at + 1] == '\n')
                {
                    at++;
                }
            }
            else if (c is '\n' or '\t' || !char.IsControl(c))
            {
                clean.Append(c);
            }
        }

        Text = Text.Insert(Caret, clean.ToString());
        Caret += clean.Length;
        Edited();
    }

    public void Backspace()
    {
        if (Caret > 0)
        {
            var from = PreviousBoundary(Caret);
            Text = Text.Remove(from, Caret - from);
            Caret = from;
            Edited();
        }
    }

    public void Delete()
    {
        if (Caret < Text.Length)
        {
            Text = Text.Remove(Caret, NextBoundary(Caret) - Caret);
            Edited();
        }
    }

    public void Left() => Caret = PreviousBoundary(Caret);

    public void Right() => Caret = NextBoundary(Caret);

    public void LineStart() => Caret = StartOfLine(Caret);

    public void LineEnd() => Caret = EndOfLine(Caret);

    public void WordLeft() => Caret = StartOfWordBefore(Caret);

    public void WordRight() => Caret = EndOfWordAfter(Caret);

    public void DeleteWordBack()
    {
        var from = StartOfWordBefore(Caret);
        Text = Text.Remove(from, Caret - from);
        Caret = from;
        Edited();
    }

    /// <summary>Deletes back to the start of the line, or the line break before it when the caret is already there.</summary>
    public void DeleteToLineStart()
    {
        var start = StartOfLine(Caret);
        var from = start == Caret && start > 0 ? start - 1 : start;
        Text = Text.Remove(from, Caret - from);
        Caret = from;
        Edited();
    }

    /// <summary>Deletes to the end of the line, or the line break after it when the caret is already there.</summary>
    public void DeleteToLineEnd()
    {
        var end = EndOfLine(Caret);
        var to = end == Caret && end < Text.Length ? end + 1 : end;
        Text = Text.Remove(Caret, to - Caret);
        Edited();
    }

    public void Clear()
    {
        Text = "";
        Caret = 0;
        _recalled = -1;
    }

    /// <summary>Hands over what was typed, without the empty lines at its end, and remembers it for the up arrow.</summary>
    public string Submit()
    {
        var text = Text.TrimEnd();
        if (text.Length > 0 && (_sent.Count == 0 || _sent[^1] != text))
        {
            _sent.Add(text);
            if (_sent.Count > MostRemembered)
            {
                _sent.RemoveAt(0);
            }
        }

        Clear();
        return text;
    }

    /// <summary>
    /// Moves the caret a row up or down, keeping its column where the row is long enough. Returns false at the first
    /// or last row, where there is nowhere to go.
    /// </summary>
    public bool MoveVertically(int rows, int width)
    {
        var layout = LayOut(width);
        var target = layout.CaretRow + rows;
        if (target < 0 || target >= layout.Rows.Count)
        {
            return false;
        }

        var row = layout.Rows[target];
        var cells = 0;
        var at = row.Start;
        while (at < row.Start + row.Length && cells < layout.CaretColumn)
        {
            var element = StringInfo.GetNextTextElement(Text, at);
            cells += ElementCells(element);
            at += element.Length;
        }

        Caret = at;
        return true;
    }

    /// <summary>Puts an earlier message in the box, or the one typed before the recall began. Returns false when there is none.</summary>
    public bool Recall(bool older)
    {
        if (older ? _recalled == 0 || _sent.Count == 0 : _recalled == -1)
        {
            return false;
        }

        if (_recalled == -1)
        {
            _draft = Text;
        }

        _recalled = older ? (_recalled == -1 ? _sent.Count - 1 : _recalled - 1) : _recalled == _sent.Count - 1 ? -1 : _recalled + 1;
        Text = _recalled == -1 ? _draft : _sent[_recalled];
        Caret = Text.Length;
        return true;
    }

    /// <summary>The rows the text takes at the width, and where the caret is among them.</summary>
    public InputLayout LayOut(int width)
    {
        var rows = new List<InputRow>();
        var caretRow = 0;
        var caretColumn = 0;
        var lineStart = 0;
        foreach (var line in Text.Split('\n'))
        {
            var rowStart = lineStart;
            var shown = new StringBuilder();
            var used = 0;
            for (var at = 0; at < line.Length;)
            {
                var element = StringInfo.GetNextTextElement(line, at);
                var cells = ElementCells(element);
                if (used + cells > width && used > 0)
                {
                    rows.Add(new InputRow(rowStart, lineStart + at - rowStart, shown.ToString()));
                    rowStart = lineStart + at;
                    shown.Clear();
                    used = 0;
                }

                if (lineStart + at == Caret)
                {
                    caretRow = rows.Count;
                    caretColumn = used;
                }

                shown.Append(element == "\t" ? TabAsSpaces : element);
                used += cells;
                at += element.Length;
            }

            if (lineStart + line.Length == Caret)
            {
                // A caret after a full row has no room there, so it starts the next one.
                if (used >= width)
                {
                    rows.Add(new InputRow(rowStart, lineStart + line.Length - rowStart, shown.ToString()));
                    rowStart = lineStart + line.Length;
                    shown.Clear();
                    used = 0;
                }

                caretRow = rows.Count;
                caretColumn = used;
            }

            rows.Add(new InputRow(rowStart, lineStart + line.Length - rowStart, shown.ToString()));
            lineStart += line.Length + 1;
        }

        return new InputLayout(rows, caretRow, caretColumn);
    }

    private static int ElementCells(string element) => element == "\t" ? TabAsSpaces.Length : Cells.ElementWidth(element);

    // Any edit ends a recall: the text on show is the user's own from then on.
    private void Edited() => _recalled = -1;

    private int PreviousBoundary(int at)
    {
        if (at == 0)
        {
            return 0;
        }

        var start = 0;
        foreach (var boundary in StringInfo.ParseCombiningCharacters(Text))
        {
            if (boundary >= at)
            {
                break;
            }

            start = boundary;
        }

        return start;
    }

    private int NextBoundary(int at) => at >= Text.Length ? Text.Length : at + StringInfo.GetNextTextElement(Text, at).Length;

    private int StartOfLine(int at)
    {
        while (at > 0 && Text[at - 1] != '\n')
        {
            at--;
        }

        return at;
    }

    private int EndOfLine(int at)
    {
        var end = Text.IndexOf('\n', at);
        return end < 0 ? Text.Length : end;
    }

    // A word is what lies between white space, so moving back skips the white space first, then the word.
    private int StartOfWordBefore(int at)
    {
        while (at > 0 && char.IsWhiteSpace(Text[at - 1]))
        {
            at--;
        }

        while (at > 0 && !char.IsWhiteSpace(Text[at - 1]))
        {
            at--;
        }

        return at;
    }

    private int EndOfWordAfter(int at)
    {
        while (at < Text.Length && char.IsWhiteSpace(Text[at]))
        {
            at++;
        }

        while (at < Text.Length && !char.IsWhiteSpace(Text[at]))
        {
            at++;
        }

        return at;
    }
}

/// <param name="Start">Where in the text the row starts.</param>
/// <param name="Length">How many characters of the text it holds.</param>
/// <param name="Shown">What to draw, with each tab as spaces.</param>
internal sealed record InputRow(int Start, int Length, string Shown);

/// <param name="CaretColumn">The cells before the caret in its row.</param>
internal sealed record InputLayout(List<InputRow> Rows, int CaretRow, int CaretColumn);
