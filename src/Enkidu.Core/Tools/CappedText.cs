using System.Text;

namespace Enkidu.Core.Tools;

/// <summary>Collects the lines a program writes without holding more than a program's output can fill.</summary>
/// <remarks>Keeps the start and the end, as the end is where a program says why it failed.</remarks>
internal sealed class CappedText
{
    private const int Part = 1_000_000;

    private readonly Lock _lock = new();
    private readonly StringBuilder _start = new();
    private readonly StringBuilder _end = new();
    private long _left;

    public void AddLine(string line)
    {
        lock (_lock)
        {
            var text = line + "\n";
            if (_start.Length < Part)
            {
                var room = Part - _start.Length;
                if (text.Length <= room)
                {
                    _start.Append(text);
                    return;
                }

                // Never inside a character.
                room -= char.IsHighSurrogate(text[room - 1]) ? 1 : 0;
                _start.Append(text, 0, room);
                text = text[room..];
            }

            _end.Append(text);
            if (_end.Length > 2 * Part)
            {
                var drop = Part + (char.IsLowSurrogate(_end[Part]) ? 1 : 0);
                _left += drop;
                _end.Remove(0, drop);
            }
        }
    }

    public override string ToString()
    {
        lock (_lock)
        {
            var end = _end.ToString();
            var drop = Math.Max(0, end.Length - Part);
            drop += drop > 0 && char.IsLowSurrogate(end[drop]) ? 1 : 0;
            var left = _left + drop;
            return left == 0
                ? _start.ToString() + end
                : $"{_start}[{left} characters are left out here.]\n{end[drop..]}";
        }
    }
}
