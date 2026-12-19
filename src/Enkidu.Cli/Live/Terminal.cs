using System.Runtime.InteropServices;

namespace Enkidu.Cli.Live;

/// <summary>What the live screen needs of a terminal: its size, the keys pressed on it, and a place to write.</summary>
internal interface ITerminal
{
    int Width { get; }

    int Height { get; }

    bool KeyAvailable { get; }

    /// <summary>The next key pressed; only called while <see cref="KeyAvailable"/> is true.</summary>
    ConsoleKeyInfo ReadKey();

    /// <summary>Writes text that may hold escape sequences, and has it shown.</summary>
    void Write(string text);
}

/// <summary>The terminal this process runs in. Ctrl+C reaches the chat as a key while it is open.</summary>
internal sealed class SystemTerminal : ITerminal, IDisposable
{
    private const int StandardOutput = -11;

    private const uint ProcessVirtualTerminalSequences = 4;

    private readonly TextWriter _output;
    private readonly bool _controlCWasInput;

    public SystemTerminal(TextWriter output)
    {
        _output = output;
        if (OperatingSystem.IsWindows())
        {
            // A console that has not been asked to read escape sequences would print them.
            var handle = GetStdHandle(StandardOutput);
            if (GetConsoleMode(handle, out var mode))
            {
                SetConsoleMode(handle, mode | ProcessVirtualTerminalSequences);
            }
        }

        _controlCWasInput = Console.TreatControlCAsInput;
        Console.TreatControlCAsInput = true;
    }

    public int Width => Math.Max(20, Console.WindowWidth);

    public int Height => Math.Max(5, Console.WindowHeight);

    public bool KeyAvailable => Console.KeyAvailable;

    public ConsoleKeyInfo ReadKey() => Console.ReadKey(intercept: true);

    public void Write(string text)
    {
        _output.Write(text);
        _output.Flush();
    }

    public void Dispose() => Console.TreatControlCAsInput = _controlCWasInput;

    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int standardHandle);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetConsoleMode(nint handle, out uint mode);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleMode(nint handle, uint mode);
}
