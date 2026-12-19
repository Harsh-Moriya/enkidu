using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Enkidu.Cli.Live;

namespace Enkidu.Api.Tests;

/// <summary>
/// A terminal as a grid of cells with a cursor, which applies the sequences the live screen writes (cursor moves,
/// erasing, line breaks, scrolling) and ignores colors. What it shows is what a person would see.
/// </summary>
internal sealed class FakeTerminal(int width = 40, int height = 12) : ITerminal
{
    private readonly ConcurrentQueue<ConsoleKeyInfo> _keys = new();
    private readonly List<string> _scrollback = [];
    private string?[][] _grid = NewGrid(width, height);
    private int _row;
    private int _column;
    private bool _pendingWrap;
    private (int Row, int Column) _saved;

    public int Width { get; private set; } = width;

    public int Height { get; private set; } = height;

    public bool KeyAvailable => !_keys.IsEmpty;

    /// <summary>The pictures drawn so far: the row and column of the cell each started in, and its sequence.</summary>
    public List<(int Row, int Column, string Sequence)> Pictures { get; } = [];

    /// <summary>Whether the cursor is shown, as the last sequence about it left it.</summary>
    public bool CursorVisible { get; private set; } = true;

    /// <summary>Everything written, escape sequences included.</summary>
    public Transcript Written { get; } = new();

    // The screen is changed by the live screen's own thread and read by the test's, so each takes the same lock.
    private readonly object _gate = new();

    public int CursorRow => _row;

    public int CursorColumn => _column;

    public ConsoleKeyInfo ReadKey() => _keys.TryDequeue(out var key) ? key : throw new InvalidOperationException("No key is waiting.");

    public void Press(params ConsoleKeyInfo[] keys)
    {
        foreach (var key in keys)
        {
            _keys.Enqueue(key);
        }
    }

    public void Type(string text) => Press([.. text.Select(c => Key(CharKey(c), c))]);

    public static ConsoleKeyInfo Key(ConsoleKey key, char character = '\0', ConsoleModifiers modifiers = 0) =>
        new(character, key, modifiers.HasFlag(ConsoleModifiers.Shift), modifiers.HasFlag(ConsoleModifiers.Alt), modifiers.HasFlag(ConsoleModifiers.Control));

    public static ConsoleKeyInfo Ctrl(char letter) =>
        Key(ConsoleKey.A + (char.ToUpperInvariant(letter) - 'A'), (char)(char.ToUpperInvariant(letter) - '@'), ConsoleModifiers.Control);

    public void Resize(int newWidth, int newHeight)
    {
        lock (_gate)
        {
            Reshape(newWidth, newHeight);
        }
    }

    private void Reshape(int newWidth, int newHeight)
    {
        var old = _grid;
        _grid = NewGrid(newWidth, newHeight);
        for (var row = 0; row < Math.Min(newHeight, old.Length); row++)
        {
            Array.Copy(old[row], _grid[row], Math.Min(newWidth, old[row].Length));
        }

        Width = newWidth;
        Height = newHeight;
        _row = Math.Min(_row, newHeight - 1);
        _column = Math.Min(_column, newWidth - 1);
    }

    /// <summary>The rows on the screen, each without the blanks at its end.</summary>
    public string[] Rows
    {
        get
        {
            lock (_gate)
            {
                return [.. _grid.Select(Text)];
            }
        }
    }

    /// <summary>What a person could scroll through: the lines that left the screen, then the screen without its empty rows at the end.</summary>
    public string[] Everything
    {
        get
        {
            lock (_gate)
            {
                var rows = _scrollback.Concat(Rows).ToList();
                while (rows.Count > 0 && rows[^1].Length == 0)
                {
                    rows.RemoveAt(rows.Count - 1);
                }

                return [.. rows];
            }
        }
    }

    public void Write(string text)
    {
        lock (_gate)
        {
            WriteLocked(text);
        }
    }

    private void WriteLocked(string text)
    {
        Written.Append(text);
        for (var at = 0; at < text.Length;)
        {
            var c = text[at];
            if (c == '\u001b')
            {
                at = Escape(text, at);
            }
            else if (c == '\r')
            {
                _column = 0;
                _pendingWrap = false;
                at++;
            }
            else if (c == '\n')
            {
                LineFeed();
                at++;
            }
            else if (c == '\a' || char.IsControl(c))
            {
                at++;
            }
            else
            {
                var element = StringInfo.GetNextTextElement(text, at);
                Put(element);
                at += element.Length;
            }
        }
    }

    private int Escape(string text, int at)
    {
        if (at + 1 >= text.Length)
        {
            return text.Length;
        }

        if (text[at + 1] == ']')
        {
            var end = at + 2;
            while (end < text.Length && text[end] != '\a' && !(text[end] == '\u001b' && end + 1 < text.Length && text[end + 1] == '\\'))
            {
                end++;
            }

            return end < text.Length && text[end] == '\a' ? end + 1 : Math.Min(end + 2, text.Length);
        }

        if (text[at + 1] == '7')
        {
            _saved = (_row, _column);
            return at + 2;
        }

        if (text[at + 1] == '8')
        {
            (_row, _column) = _saved;
            _pendingWrap = false;
            return at + 2;
        }

        if (text[at + 1] == 'P')
        {
            // A picture: up to the string terminator. It covers cells and draws nothing in them.
            var stop = text.IndexOf("\u001b\\", at + 2, StringComparison.Ordinal);
            var finish = stop < 0 ? text.Length : stop + 2;
            Pictures.Add((_scrollback.Count + _row, _column, text[at..finish]));
            return finish;
        }

        if (text[at + 1] != '[')
        {
            return at + 2;
        }

        var final = at + 2;
        while (final < text.Length && text[final] is not (>= '@' and <= '~'))
        {
            final++;
        }

        if (final >= text.Length)
        {
            return text.Length;
        }

        var parameters = text[(at + 2)..final];
        Apply(parameters, text[final]);
        return final + 1;
    }

    private void Apply(string parameters, char final)
    {
        var privateMode = parameters.StartsWith('?');
        var numbers = parameters.TrimStart('?').Split(';', StringSplitOptions.RemoveEmptyEntries).Select(part => int.TryParse(part, out var n) ? n : 0).ToArray();
        var n1 = numbers.Length > 0 ? numbers[0] : 0;
        var count = Math.Max(1, n1);
        _pendingWrap = false;
        switch (final)
        {
            case 'A':
                _row = Math.Max(0, _row - count);
                break;
            case 'B':
                _row = Math.Min(Height - 1, _row + count);
                break;
            case 'C':
                _column = Math.Min(Width - 1, _column + count);
                break;
            case 'D':
                _column = Math.Max(0, _column - count);
                break;
            case 'J':
                EraseDisplay(n1);
                break;
            case 'K':
                EraseLine(n1);
                break;
            case 'H':
                _row = 0;
                _column = 0;
                break;
            case 'h' or 'l' when privateMode && numbers.Contains(25):
                CursorVisible = final == 'h';
                break;
        }
    }

    private void EraseDisplay(int mode)
    {
        if (mode == 2)
        {
            _grid = NewGrid(Width, Height);
            return;
        }

        EraseLine(0);
        for (var row = _row + 1; row < Height; row++)
        {
            _grid[row] = new string?[Width];
        }
    }

    private void EraseLine(int mode)
    {
        for (var column = mode == 1 ? 0 : _column; column < (mode == 1 ? _column + 1 : Width); column++)
        {
            _grid[_row][column] = null;
        }

        if (mode == 2)
        {
            _grid[_row] = new string?[Width];
        }
    }

    private void Put(string element)
    {
        var cells = Cells.Width(element);
        if (cells == 0)
        {
            // A mark that joins the character before it.
            var column = _pendingWrap ? _column : _column - 1;
            if (column >= 0 && _grid[_row][column] is { } before)
            {
                _grid[_row][column] = before + element;
            }

            return;
        }

        if (_pendingWrap || _column + cells > Width)
        {
            _column = 0;
            LineFeed();
        }

        _grid[_row][_column] = element;
        for (var extra = 1; extra < cells; extra++)
        {
            _grid[_row][_column + extra] = "";
        }

        _column += cells;
        if (_column >= Width)
        {
            _column = Width - 1;
            _pendingWrap = true;
        }
    }

    private void LineFeed()
    {
        _pendingWrap = false;
        if (_row == Height - 1)
        {
            _scrollback.Add(Text(_grid[0]));
            _grid = [.. _grid.Skip(1), new string?[Width]];
        }
        else
        {
            _row++;
        }
    }

    private static string?[][] NewGrid(int columns, int rows) => [.. Enumerable.Range(0, rows).Select(_ => new string?[columns])];

    private static string Text(string?[] row) => string.Concat(row.Select(cell => cell ?? " ")).TrimEnd();

    private static ConsoleKey CharKey(char c) => c switch
    {
        ' ' => ConsoleKey.Spacebar,
        >= 'a' and <= 'z' => ConsoleKey.A + (c - 'a'),
        >= 'A' and <= 'Z' => ConsoleKey.A + (c - 'A'),
        >= '0' and <= '9' => ConsoleKey.D0 + (c - '0'),
        _ => ConsoleKey.NoName,
    };

    /// <summary>Everything written, which the test reads while the live screen may still be writing.</summary>
    internal sealed class Transcript
    {
        private readonly StringBuilder _text = new();

        public int Length
        {
            get
            {
                lock (_text)
                {
                    return _text.Length;
                }
            }
        }

        public void Append(string text)
        {
            lock (_text)
            {
                _text.Append(text);
            }
        }

        public override string ToString()
        {
            lock (_text)
            {
                return _text.ToString();
            }
        }

        public string ToString(int start, int length)
        {
            lock (_text)
            {
                return _text.ToString(start, length);
            }
        }
    }
}
