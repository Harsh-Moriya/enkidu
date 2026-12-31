using System.CommandLine;

namespace Enkidu.Cli;

/// <summary>The commands <c>enkidu backup</c> and <c>enkidu restore</c>.</summary>
internal static class BackupCommands
{
    private const int NamedFolders = 10;

    public static Command Backup(Installation installation, Func<DateTime> now, Func<TextWriter> openOutput)
    {
        var output = new Option<string?>("--output")
        {
            Description = "Where to save it: a file name, or a folder to put enkidu-backup-<date>-<time>.zip in. Else the folder you are in.",
        };
        var backup = new Command(
            "backup",
            "Save a zip of the service's home folder to this computer: settings, agents, knowledge, files and chats. Keys are not in it. With --remote it is the server's.")
        {
            output,
        };
        backup.SetAction(async (result, _) =>
        {
            var target = Target(result.GetValue(output), "enkidu-backup", now());
            // Refused before anything is fetched, so that no existing file is replaced.
            if (File.Exists(target))
            {
                throw new ServiceException($"{target} already exists. Choose another name, or remove it first.");
            }

            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            // A name of its own until the whole of it is here, so that a lost connection leaves no zip that looks whole.
            var partial = target + ".part";
            long size;
            try
            {
                size = await service.DownloadBackupAsync(partial, CancellationToken.None);
                File.Move(partial, target);
            }
            catch
            {
                File.Delete(partial);
                throw;
            }

            await openOutput().WriteLineAsync($"Saved {target} ({FileListing.Size(size)}). Keys are not in it. Anyone with the file can read your chats, so keep it as private as they are.");
            return 0;
        });
        return backup;
    }

    public static Command Restore(Installation installation, Func<TextWriter> openOutput, ProviderTerminal terminal)
    {
        var file = new Argument<string>("file") { Description = "A zip made by enkidu backup or enkidu move." };
        var replace = new Option<bool>("--replace")
        {
            Description = "When this computer's home folder already holds data, move it aside, to a folder beside it that is kept, and restore into a fresh one.",
        };
        var ifUnused = new Option<bool>("--if-unused")
        {
            Description = "Also restore over a home folder where nothing has been said yet, such as one a new service has made, setting it aside.",
        };
        var restore = new Command(
            "restore", "Put a backup in place of this computer's home folder. The service must be stopped. Only a move file holds keys.")
        {
            file,
            replace,
            ifUnused,
        };
        restore.SetAction(result =>
        {
            CliApp.RefuseRemote(installation, "restore");
            var outcome = (installation.Restore ?? throw new ServiceException("This enkidu cannot restore."))(new RestoreRequest(
                Path.GetFullPath(result.GetValue(file)!), result.GetValue(replace), result.GetValue(ifUnused), () => Code(terminal, openOutput())));
            var output = openOutput();
            output.WriteLine(
                $"Restored {outcome.Files} files into {outcome.Home}, from a backup made by enkidu {outcome.Version} on {outcome.CreatedAt:yyyy-MM-dd HH:mm} UTC.");
            if (outcome.SetAside is not null)
            {
                output.WriteLine($"What was there is now {outcome.SetAside}. Delete it once you no longer need it.");
            }

            if (outcome.FromAnotherSystem)
            {
                output.WriteLine("The backup is from another kind of system: Windows and Linux name folders differently, so no folder setting was changed.");
            }

            if (outcome.Missing is { Count: > 0 } missing)
            {
                output.WriteLine("Not on this computer, though chats or settings name them:");
                foreach (var folder in missing.Take(NamedFolders))
                {
                    output.WriteLine($"  {TerminalText.Clean(folder)}");
                }

                if (missing.Count > NamedFolders)
                {
                    output.WriteLine($"  and {missing.Count - NamedFolders} more.");
                }
            }

            output.WriteLine(outcome.Keys is { Count: > 0 } keys
                ? $"The keys came with it, in {string.Join(" and ", keys)}; what was here before is kept beside them. The service starts with your next enkidu command."
                : "Keys are not in a backup: store them again with `enkidu providers add`. The service starts with your next enkidu command.");
            return 0;
        });
        return restore;
    }

    // Asked, or read from a line that is piped in, as by a script.
    private static string Code(ProviderTerminal terminal, TextWriter output)
    {
        if (terminal.ReadKey is null)
        {
            return terminal.Input.ReadLine()?.Trim() ?? "";
        }

        output.Write("Code of this move file: ");
        return terminal.ReadLine()?.Trim() ?? "";
    }

    /// <summary>Where a zip is saved: a folder is given the usual name, and anything else is the file.</summary>
    public static string Target(string? output, string prefix, DateTime now)
    {
        var name = $"{prefix}-{now:yyyyMMdd-HHmmss}.zip";
        if (output is null)
        {
            return Path.Combine(Environment.CurrentDirectory, name);
        }

        var full = Path.GetFullPath(output);
        return Directory.Exists(full) ? Path.Combine(full, name) : full;
    }
}
