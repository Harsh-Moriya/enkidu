using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;

namespace Enkidu.Core.CustomTools;

/// <summary>A custom tool as a tool the model can call: asked about until trusted, then run with only its own secrets.</summary>
public static class CustomTool
{
    private const int LongestShownCall = 2000;

    private const int MostFilesShown = 20;

    /// <param name="secrets">Whose names are kept out of the environment of the tool, except those it declares.</param>
    /// <param name="trusted">What the user has said may run.</param>
    /// <param name="sandbox">Confines the tool where the turn's rule says so.</param>
    /// <param name="report">Told of each run, for the service log.</param>
    public static Tool Create(
        CustomToolDefinition tool, Secrets secrets, TrustedTools trusted, Sandbox sandbox, Action<ProgramRun>? report = null)
    {
        // The fingerprint this turn's last question showed. Kept with the turn's own tool, so that a yes in one chat can only
        // trust what that chat was shown, and null when the tool was trusted as it was looked at.
        var shown = new StrongBox<string?>();
        return new(
            new ToolDefinition(tool.Name, tool.Description, tool.Parameters),
            (arguments, context) => Examine(tool, arguments, context, trusted, sandbox, shown),
            (arguments, context, cancellationToken) =>
                RunAsync(tool, arguments, context, secrets, trusted, sandbox, shown, report, cancellationToken));
    }

    private static ToolIntent Examine(
        CustomToolDefinition tool, JsonElement arguments, ToolContext context, TrustedTools trusted, Sandbox sandbox, StrongBox<string?> shown)
    {
        CheckRequired(tool, arguments);
        var folder = ReadUnchanged(tool);
        var call = Shown(arguments);
        var confined = sandbox.Confines(context.Sandbox?.Mode);
        var before = trusted.Find(tool.Space, tool.Name);
        if (TrustedTools.Covers(before, folder.Hash, confined))
        {
            shown.Value = null;
            return new ToolIntent($"Run the custom tool {tool.Name}{InSpace(tool)} with:\n{call}");
        }

        // Whoever says yes is shown what runs, and only that can be trusted by their yes.
        shown.Value = folder.Hash;
        var change = before is null ? "It is new."
            : before == folder.Hash + TrustedTools.ConfinedMark ? "You trusted it only to run confined."
            : "It has changed since you trusted it.";
        var gets = tool.Secrets.Count == 0 ? "is given no secrets" : $"is given only these secrets: {string.Join(", ", tool.Secrets)}";
        var files = folder.Files.Count > MostFilesShown
            ? $"{string.Join(", ", folder.Files.Take(MostFilesShown))} and {folder.Files.Count - MostFilesShown} more"
            : string.Join(", ", folder.Files);
        return new ToolIntent(
            $"Trust and run the custom tool {tool.Name}{InSpace(tool)}? {change}\n"
            + $"{Rights(tool, context, sandbox)}, and {gets}.\n"
            + $"  command: {string.Join(' ', tool.Command)}\n"
            + $"  folder: {tool.Folder}\n"
            + $"  files: {files} ({Count(folder.Files.Count)}, {Size(folder.Bytes)}, fingerprint {folder.Hash[..8]})\n"
            + $"Call: {call}",
            MustAsk: true,
            AskEvenIfGranted: true);
    }

    private static async Task<ToolOutput> RunAsync(
        CustomToolDefinition tool,
        JsonElement arguments,
        ToolContext context,
        Secrets secrets,
        TrustedTools trusted,
        Sandbox sandbox,
        StrongBox<string?> shown,
        Action<ProgramRun>? report,
        CancellationToken cancellationToken)
    {
        // Looked at again, as the files could have been changed while the user was being asked.
        var folder = Read(tool);
        var confined = sandbox.Confines(context.Sandbox?.Mode);
        if (!TrustedTools.Covers(trusted.Find(tool.Space, tool.Name), folder.Hash, confined))
        {
            if (shown.Value != folder.Hash)
            {
                throw new ToolException(
                    $"The custom tool {tool.Name} changed while the user was being asked, so it was not run. Call it again, and they will be asked about the new version.");
            }

            trusted.Trust(tool.Space, tool.Name, confined ? folder.Hash + TrustedTools.ConfinedMark : folder.Hash);
        }

        // One yes is one trust: it is not there for the next time the folder changes.
        shown.Value = null;
        Unchanged(tool);

        var info = new ProcessStartInfo(Program(tool)) { WorkingDirectory = tool.Folder };
        foreach (var argument in tool.Command.Skip(1))
        {
            info.ArgumentList.Add(argument);
        }

        // The tool has the user's rights, but of the keys that Enkidu was given only the ones it declared.
        foreach (var name in secrets.Names())
        {
            info.Environment.Remove(name);
        }

        foreach (var name in tool.Secrets)
        {
            info.Environment[name] = secrets.FromFile(name) ?? throw new ToolException(
                $"The custom tool {tool.Name} needs the secret {name}, which is not set. Add a line {name}=<value> to secrets.env.");
        }

        // Confined, it reads its own folder and changes only the working folder, which it is told of as it is mounted.
        var working = context.WorkingDirectory;
        if (sandbox.Confine(info, context.Sandbox?.Mode, Reach(tool, working)) && working is not null)
        {
            working = Sandbox.Real(working);
        }

        if (working is not null)
        {
            info.Environment["ENKIDU_WORKING_FOLDER"] = working;
        }

        // The fingerprint leaves out the folder's __pycache__, so Python is kept from running what is there: it writes no
        // compiled files, and looks for them in a folder that is never made.
        info.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        info.Environment["PYTHONPYCACHEPREFIX"] = Path.Combine(Path.GetTempPath(), $"enkidu-no-cache-{Guid.NewGuid():N}");

        var clock = Stopwatch.StartNew();
        var outcome = "could not be started or was stopped at its time limit";
        string output, errors;
        int exitCode;
        try
        {
            (output, errors, exitCode) = await Processes.RunAsync(info, arguments.GetRawText(), tool.TimeoutSeconds, "tool", cancellationToken, apart: true);
            outcome = $"exit code {exitCode}";
        }
        catch (OperationCanceledException)
        {
            outcome = "cancelled";
            throw;
        }
        finally
        {
            report?.Invoke(new ProgramRun("custom tool", tool.Name, tool.Space, outcome, clock.Elapsed));
        }

        if (exitCode != 0)
        {
            throw new ToolException(
                $"The custom tool {tool.Name} failed with exit code {exitCode}.\n{(output + errors).Trim()}");
        }

        return output.Length == 0 ? "(No output.)" : output;
    }

    private static SandboxReach Reach(CustomToolDefinition tool, string? working) =>
        new(tool.Network, working is null ? [] : [working], tool.Folder, [tool.Folder]);

    // What the tool can reach, as the user is told when asked to trust it.
    private static string Rights(CustomToolDefinition tool, ToolContext context, Sandbox sandbox)
    {
        if (!sandbox.Confines(context.Sandbox?.Mode))
        {
            return "It runs with your rights";
        }

        var changes = context.WorkingDirectory is { } working ? $"can change files only in {working}" : "can change no files";
        return $"It runs confined: it reads its own folder, {changes}, {(tool.Network ? "can reach the network" : "has no network")}";
    }

    // The files are fingerprinted first, so that a TOOL.md changed before or after is caught either way, and what the
    // question shows and what runs are the command and secrets of the files that were fingerprinted.
    private static ToolFolder ReadUnchanged(CustomToolDefinition tool)
    {
        var folder = Read(tool);
        Unchanged(tool);
        return folder;
    }

    private static void Unchanged(CustomToolDefinition tool)
    {
        if (SharedFile.ReadAllText(Path.Combine(tool.Folder, CustomToolLibrary.FileName)) != tool.Source)
        {
            throw new ToolException(
                $"The {CustomToolLibrary.FileName} of the custom tool {tool.Name} was changed during this reply, so it was not run. The new version can be called from the next message.");
        }
    }

    private static ToolFolder Read(CustomToolDefinition tool)
    {
        try
        {
            var (folder, problem) = ToolFolder.Read(tool.Folder);
            return folder ?? throw new ToolException($"The custom tool {tool.Name} cannot be used: {problem}");
        }
        catch (DirectoryNotFoundException)
        {
            throw new ToolException($"The custom tool {tool.Name} is not there any more.");
        }
    }

    // A file in the tool's own folder is meant before a program of that name elsewhere.
    private static string Program(CustomToolDefinition tool)
    {
        var program = tool.Command[0];
        var inFolder = Path.Combine(tool.Folder, program);
        return Path.IsPathFullyQualified(program) ? program : File.Exists(inFolder) ? inFolder : program;
    }

    // What the model has to give is checked before the user is asked about the call.
    private static void CheckRequired(CustomToolDefinition tool, JsonElement arguments)
    {
        if (!tool.Parameters.TryGetProperty("required", out var required) || required.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var missing = required.EnumerateArray()
            .Select(name => name.GetString())
            .OfType<string>()
            .Where(name => !arguments.TryGetProperty(name, out _))
            .ToArray();
        if (missing.Length > 0)
        {
            throw new ToolException($"{string.Join(", ", missing)} {(missing.Length == 1 ? "is" : "are")} required.");
        }
    }

    internal static string Shown(JsonElement arguments)
    {
        var text = arguments.GetRawText();
        return text.Length <= LongestShownCall ? text : $"{text[..LongestShownCall]}... ({text.Length - LongestShownCall} more characters)";
    }

    private static string InSpace(CustomToolDefinition tool) => tool.Space is null ? "" : $" (space: {tool.Space})";

    private static string Count(int files) => files == 1 ? "1 file" : $"{files} files";

    private static string Size(long bytes) =>
        bytes < 1024 ? $"{bytes} bytes" : string.Create(CultureInfo.InvariantCulture, $"{Math.Round(bytes / 1024.0, 1)} KB");
}
