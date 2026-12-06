using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tools;

/// <summary>The tool <c>shell</c>: one command, run by the computer's shell in the conversation's working folder.</summary>
public static class ShellTool
{
    private const int DefaultSeconds = 120;

    private const int LongestSeconds = 600;

    private const int LongestCommand = 8000;

    // What a program that has exited may still be writing, and how long its output is waited for.
    private static readonly TimeSpan OutputGrace = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan StopGrace = TimeSpan.FromSeconds(10);

    private static readonly ToolDefinition Definition = new(
        "shell",
        "Runs a command in the conversation's working folder, in PowerShell on Windows and bash elsewhere, and "
        + "returns what it wrote and its exit code. The command gets no input. Use it for what the other tools "
        + "cannot do, such as building, testing, searching many files or using git.",
        JsonElement.Parse(
            $$"""
            {
              "type": "object",
              "properties": {
                "command": { "type": "string", "description": "The command to run." },
                "timeout_seconds": {
                  "type": "integer",
                  "minimum": 1,
                  "maximum": {{LongestSeconds}},
                  "description": "How long it may run before it is stopped. {{DefaultSeconds}} if not given."
                }
              },
              "required": ["command"]
            }
            """));

    /// <param name="secrets">Whose names are kept out of the environment of the command, so that it cannot use them.</param>
    public static Tool Create(Secrets secrets) => new(
        Definition,
        (arguments, context) => Examine(arguments, context),
        (arguments, context, cancellationToken) => RunAsync(arguments, context, secrets, cancellationToken));

    private static ToolIntent Examine(JsonElement arguments, ToolContext context)
    {
        var (command, seconds, folder, _) = Plan(arguments, context);
        return new ToolIntent($"Run in {folder}, and stop after {Seconds(seconds)}:\n{command}");
    }

    private static async Task<ToolOutput> RunAsync(
        JsonElement arguments, ToolContext context, Secrets secrets, CancellationToken cancellationToken)
    {
        var (command, seconds, folder, shell) = Plan(arguments, context);
        var info = new ProcessStartInfo(shell.File)
        {
            WorkingDirectory = folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true,
        };
        foreach (var argument in shell.Arguments(command))
        {
            info.ArgumentList.Add(argument);
        }

        // The command has the user's rights, but not the keys that Enkidu was given.
        foreach (var name in secrets.Names())
        {
            info.Environment.Remove(name);
        }

        using var process = new Process { StartInfo = info };
        try
        {
            process.Start();
        }
        catch (Exception exception) when (exception is Win32Exception or IOException)
        {
            throw new ToolException($"{shell.File} could not be started: {exception.Message}");
        }

        // A command that waits for input meets the end of it, rather than waiting for ever.
        process.StandardInput.Close();
        var output = new CappedText();
        var readers = Task.WhenAll(PumpAsync(process.StandardOutput, output), PumpAsync(process.StandardError, output));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            await process.WaitForExitAsync(stop.Token);
        }
        catch (OperationCanceledException)
        {
            await EndAsync(process, readers);
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new ToolException($"The command was stopped after {Seconds(seconds)}. What it had written by then:\n{output}");
        }

        // Output still to come from a program that has exited is short; a program it started may hold the pipes open.
        await Task.WhenAny(readers, Task.Delay(OutputGrace, CancellationToken.None));
        var text = output.ToString();
        return $"{(text.Length == 0 ? "(No output.)\n" : text)}[Exit code {process.ExitCode}]";
    }

    private static (string Command, int Seconds, string Folder, Shell Shell) Plan(JsonElement arguments, ToolContext context)
    {
        var command = ToolArguments.Text(arguments, "command", "the command to run");
        if (string.IsNullOrWhiteSpace(command) || command.Contains('\0'))
        {
            throw new ToolException("command is required: the command to run.");
        }

        if (command.Length > LongestCommand)
        {
            throw new ToolException(
                $"command is longer than {LongestCommand} characters. Put it in a file with write_file and run the file.");
        }

        var seconds = ToolArguments.Count(arguments, "timeout_seconds", 1, LongestSeconds) ?? DefaultSeconds;
        if (context.WorkingDirectory is not { } folder)
        {
            throw new ToolException("This conversation has no working folder, so the shell has nowhere to start.");
        }

        if (!Directory.Exists(folder))
        {
            throw new ToolException($"The working folder {folder} is not there any more.");
        }

        var shell = Shells.Find() ?? throw new ToolException(
            OperatingSystem.IsWindows() ? "Neither pwsh nor powershell is on the PATH." : "Neither bash nor sh is on the PATH.");
        return (command, seconds, folder, shell);
    }

    private static string Seconds(int count) => count == 1 ? "1 second" : $"{count} seconds";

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

    /// <summary>Stops the command and everything it started, and waits for what it had written.</summary>
    private static async Task EndAsync(Process process, Task readers)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
            // It ended by itself in the meantime, or a part of it could not be reached.
        }

        // Bounded, as a part of the tree that could not be reached would keep it waiting.
        await Task.WhenAny(process.WaitForExitAsync(CancellationToken.None), Task.Delay(StopGrace));
        await Task.WhenAny(readers, Task.Delay(OutputGrace, CancellationToken.None));
    }
}
