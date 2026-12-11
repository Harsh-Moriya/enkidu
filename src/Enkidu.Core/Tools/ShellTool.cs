using System.Diagnostics;
using System.Text.Json;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tools;

/// <summary>The tool <c>shell</c>: one command, run by the computer's shell in the conversation's working folder.</summary>
public static class ShellTool
{
    private const int DefaultSeconds = 120;

    private const int LongestSeconds = 600;

    private const int LongestCommand = 8000;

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
    /// <param name="sandbox">Confines the command where the conversation's rule says so.</param>
    public static Tool Create(Secrets secrets, Sandbox sandbox) => new(
        Definition,
        (arguments, context) => Examine(arguments, context),
        (arguments, context, cancellationToken) => RunAsync(arguments, context, secrets, sandbox, cancellationToken));

    private static ToolIntent Examine(JsonElement arguments, ToolContext context)
    {
        var (command, seconds, folder, _) = Plan(arguments, context);
        return new ToolIntent($"Run in {folder}, and stop after {Processes.Seconds(seconds)}:\n{command}");
    }

    private static async Task<ToolOutput> RunAsync(
        JsonElement arguments, ToolContext context, Secrets secrets, Sandbox sandbox, CancellationToken cancellationToken)
    {
        var (command, seconds, folder, shell) = Plan(arguments, context);
        var info = new ProcessStartInfo(shell.File) { WorkingDirectory = folder };
        foreach (var argument in shell.Arguments(command))
        {
            info.ArgumentList.Add(argument);
        }

        // The command has the user's rights, but not the keys that Enkidu was given.
        foreach (var name in secrets.Names())
        {
            info.Environment.Remove(name);
        }

        sandbox.Confine(info, context.Sandbox, folder);
        // A command that waits for input meets the end of it, rather than waiting for ever.
        var (text, _, exitCode) = await Processes.RunAsync(info, input: null, seconds, "command", cancellationToken);
        return $"{(text.Length == 0 ? "(No output.)\n" : text)}[Exit code {exitCode}]";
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
}
