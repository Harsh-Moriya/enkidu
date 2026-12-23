using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Enkidu.Core.Tools;

/// <summary>
/// Runs a program for a tool: what it wrote and how it ended. When it is stopped, at its time limit or by a cancel,
/// everything it started is stopped with it; what it leaves running after it ends by itself is not.
/// </summary>
internal static class Processes
{
    // What a program that has exited may still be writing, and how long its output is waited for.
    private static readonly TimeSpan OutputGrace = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan StopGrace = TimeSpan.FromSeconds(10);

    private static readonly BlockingCollection<Action> Starting = StartingThread();

    /// <summary>
    /// Runs what starts a program on a thread that lasts as long as Enkidu. Linux ties bubblewrap's
    /// <c>--die-with-parent</c> to the thread that started the program, and the thread pool ends threads that have been idle
    /// for a while, which would kill what they started. Only what <paramref name="start"/> does before it first waits
    /// runs there.
    /// </summary>
    public static Task<T> StartAsync<T>(Func<T> start)
    {
        var started = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Starting.Add(() =>
        {
            try
            {
                started.SetResult(start());
            }
            catch (Exception exception)
            {
                started.SetException(exception);
            }
        });

        return started.Task;
    }

    private static BlockingCollection<Action> StartingThread()
    {
        var waiting = new BlockingCollection<Action>();
        new Thread(() =>
        {
            foreach (var start in waiting.GetConsumingEnumerable())
            {
                start();
            }
        })
        {
            IsBackground = true,
            Name = "program starter",
        }.Start();
        return waiting;
    }

    /// <summary>Starts a program in the given folder, gives it the input, and waits for it to end or to be stopped.</summary>
    /// <param name="info">The program, its arguments, folder and environment. The streams are set up here.</param>
    /// <param name="input">What it reads from its standard input, then meets the end of it; none if null.</param>
    /// <param name="seconds">How long it may run.</param>
    /// <param name="what">What the user asked for, such as "command", for the message when it is stopped.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <param name="apart">Whether what it writes as errors is kept apart from the rest, instead of among it in the order written.</param>
    /// <exception cref="ToolException">It could not be started, or ran too long.</exception>
    /// <exception cref="OperationCanceledException">The call was cancelled.</exception>
    public static async Task<(string Output, string Errors, int ExitCode)> RunAsync(
        ProcessStartInfo info, string? input, int seconds, string what, CancellationToken cancellationToken, bool apart = false)
    {
        info.RedirectStandardInput = true;
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        info.StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        info.StandardOutputEncoding = Encoding.UTF8;
        info.StandardErrorEncoding = Encoding.UTF8;
        info.CreateNoWindow = true;

        using var process = new Process { StartInfo = info };
        try
        {
            await StartAsync(process.Start);
        }
        catch (Exception exception) when (exception is Win32Exception or IOException)
        {
            throw new ToolException($"{info.FileName} could not be started: {exception.Message}");
        }

        var output = new CappedText();
        var errors = apart ? new CappedText() : output;
        var readers = Task.WhenAll(PumpAsync(process.StandardOutput, output), PumpAsync(process.StandardError, errors));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            // Inside the time limit, as a program that never reads its input would keep a long input waiting.
            await GiveAsync(process, input, stop.Token);
            await process.WaitForExitAsync(stop.Token);
        }
        catch (OperationCanceledException)
        {
            await EndAsync(process, readers);
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new ToolException($"The {what} was stopped after {Seconds(seconds)}. What it had written by then:\n{output}");
        }

        // Output still to come from a program that has exited is short; a program it started may hold the pipes open.
        await Task.WhenAny(readers, Task.Delay(OutputGrace, CancellationToken.None));
        return (output.ToString(), apart ? errors.ToString() : "", process.ExitCode);
    }

    public static string Seconds(int count) => count == 1 ? "1 second" : $"{count} seconds";

    // A program that waits for input meets the end of it, rather than waiting for ever.
    private static async Task GiveAsync(Process process, string? input, CancellationToken cancellationToken)
    {
        try
        {
            if (input is not null)
            {
                await process.StandardInput.WriteAsync(input.AsMemory(), cancellationToken);
            }

            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // It ended, or closed its input, without reading all of it.
        }
    }

    private static async Task PumpAsync(StreamReader reader, CappedText output)
    {
        try
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                output.AddLine(line);
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            // The pipe was closed under it, as it is when the process ends.
        }
    }

    /// <summary>Stops the program and everything it started, and waits for what it had written.</summary>
    private static async Task EndAsync(Process process, Task readers)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or AggregateException)
        {
            // It ended by itself in the meantime, or a part of it could not be reached.
        }

        // Bounded, as a part of the tree that could not be reached would keep it waiting.
        await Task.WhenAny(process.WaitForExitAsync(CancellationToken.None), Task.Delay(StopGrace));
        await Task.WhenAny(readers, Task.Delay(OutputGrace, CancellationToken.None));
    }
}
