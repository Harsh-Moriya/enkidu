namespace Enkidu.Core;

/// <summary>
/// Keeps the thread pool from running short on Windows, where reading what a program writes holds a pool thread until the
/// program writes something. A quiet program, such as a running command or an MCP server, holds two, and with enough of
/// them everything else waits for a thread, time limits included.
/// </summary>
public static class ThreadFloor
{
    /// <summary>The threads the pool makes as soon as there is work for them, rather than a few each second.</summary>
    public const int Windows = 96;

    /// <summary>Raises the pool's floor to <see cref="Windows"/>, and leaves a higher one as it is. Other systems hold no thread.</summary>
    public static void Raise()
    {
        if (OperatingSystem.IsWindows())
        {
            ThreadPool.GetMinThreads(out var workers, out var completions);
            ThreadPool.SetMinThreads(Math.Max(workers, Windows), completions);
        }
    }
}
