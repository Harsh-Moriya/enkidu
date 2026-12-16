using System.CommandLine;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>The commands under <c>enkidu files</c>.</summary>
internal static class FileCommands
{
    public static Option<string?> SpaceOption() => new("--space")
    {
        Description = "Only the files in this space's files folder: a name from \"enkidu spaces\".",
    };

    public static Option<string?> TaskOption() => new("--task")
    {
        Description = "Only the files the runs of this task made: a name from \"enkidu tasks\".",
    };

    public static Option<string?> StateOption()
    {
        var state = new Option<string?>("--state") { Description = "Only files that are present, missing or removed. Without it, those present or missing." };
        state.AcceptOnlyFromAmong(FileStates.All.ToArray());
        return state;
    }

    /// <summary>Opens a file with the program the system uses for it, and says so.</summary>
    /// <param name="remote">Whether the service is on another computer, where the file is not here to open.</param>
    public static async Task<string> OpenAsync(ServiceClient service, AgentFile found, bool remote, Action<string> openFile)
    {
        if (found.State != FileStates.Present)
        {
            throw new ServiceException($"The file {found.Path} is {found.State}, so there is nothing to open.");
        }

        if (FileOpener.RunsAsProgram(found.Name))
        {
            throw new ServiceException(
                $"{found.Name} is a program or a script, and opening it would run it. Enkidu does not do that for a file an agent wrote. "
                + $"If you trust it, it is at {found.FullPath}.");
        }

        if (!remote)
        {
            openFile(found.FullPath!);
            return $"Opened {found.Path}.";
        }

        // A copy is made here, which edits do not go back from.
        var copy = Path.Combine(Directory.CreateTempSubdirectory("enkidu-").FullName, found.Name);
        await service.DownloadFileAsync(found.Id, copy, CancellationToken.None);
        openFile(copy);
        return $"Opened a copy of {found.Path} at {copy}. Changes to it do not go back.";
    }

    /// <summary>The query that narrows the list to what was asked.</summary>
    public static async Task<string> QueryAsync(ServiceClient service, string? space, string? task, string? state)
    {
        var parts = new List<string>();
        if (await KnowledgeCommands.SpaceIdAsync(service, space) is { } spaceId)
        {
            parts.Add($"spaceId={spaceId}");
        }

        if (task is not null)
        {
            var tasks = (await service.ListTasksAsync(CancellationToken.None)).Items;
            var found = tasks.FirstOrDefault(item => item.Name == task)
                ?? (tasks.Where(item => item.Name.EndsWith($":{task}", StringComparison.Ordinal)).ToArray() is [var only] ? only : null)
                ?? throw new ServiceException($"There is no task named {task}. \"enkidu tasks\" lists them.");
            parts.Add($"taskId={found.Id}");
        }

        if (state is not null)
        {
            parts.Add($"state={state}");
        }

        return parts.Count == 0 ? "" : $"?{string.Join('&', parts)}";
    }

    public static void Add(Command group, Installation installation, Func<TextWriter> openOutput, Action<string> openFile)
    {
        var file = new Argument<string>("file") { Description = "The file: its path, such as report/q3.md or files/report/q3.md, or the id from the list, or the end of it." };

        var show = new Command("show", "Show what is known about a file: where it came from, what it holds and when it changed.") { file };
        show.SetAction(async (result, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var found = await FileListing.FindAsync(service, result.GetValue(file)!, CancellationToken.None);
            await WriteAsync(FileListing.Details(found, TimeZoneInfo.Local));
            return 0;
        });

        var open = new Command("open", "Open a file with the program your system uses for it. A program is not opened.") { file };
        open.SetAction(async (result, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var found = await FileListing.FindAsync(service, result.GetValue(file)!, CancellationToken.None);
            await WriteAsync([await OpenAsync(service, found, installation.Remote is not null, openFile)]);
            return 0;
        });

        var renamed = new Argument<string>("name") { Description = "A new file name, which renames it where it is, or a path with folders, which moves it inside the same files folder." };
        var rename = new Command("rename", "Give a file another name, or move it to another folder of the same files folder.") { file, renamed };
        rename.SetAction(async (result, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var found = await FileListing.FindAsync(service, result.GetValue(file)!, CancellationToken.None);
            var to = result.GetValue(renamed)!;
            var changed = await service.ChangeFileAsync(
                found.Id,
                to.Contains('/') || to.Contains('\\') ? new AgentFileChange(Path: to) : new AgentFileChange(Name: to),
                CancellationToken.None);
            await WriteAsync([$"Now {changed.Path}."]);
            return 0;
        });

        var text = new Argument<string>("text") { Description = "What the file holds, on one line. An empty text takes the description away." };
        var describe = new Command("describe", "Say what a file holds, so a list shows it.") { file, text };
        describe.SetAction(async (result, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var found = await FileListing.FindAsync(service, result.GetValue(file)!, CancellationToken.None);
            var changed = await service.ChangeFileAsync(found.Id, new AgentFileChange(Description: result.GetValue(text)!), CancellationToken.None);
            await WriteAsync([changed.Description is null ? $"Took the description of {changed.Path} away." : $"Described {changed.Path}."]);
            return 0;
        });

        var yes = new Option<bool>("--yes") { Description = "Remove without asking." };
        var remove = new Command("remove", "Take a file away. It is moved into removed/, not deleted.") { file, yes };
        remove.SetAction(async (result, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var found = await FileListing.FindAsync(service, result.GetValue(file)!, CancellationToken.None);
            if (!result.GetValue(yes) && !await TeamCommands.ConfirmRemovalAsync("file", found.Path, "copy", openOutput()))
            {
                return 1;
            }

            var removed = await service.RemoveFileAsync(found.Id, CancellationToken.None);
            await WriteAsync([removed.State == FileStates.Removed && removed.Path != found.Path ? $"Moved {found.Path} to {removed.Path}." : $"Removed {found.Path}."]);
            return 0;
        });

        group.Subcommands.Add(show);
        group.Subcommands.Add(open);
        group.Subcommands.Add(rename);
        group.Subcommands.Add(describe);
        group.Subcommands.Add(remove);

        async Task WriteAsync(IEnumerable<string> lines)
        {
            var output = openOutput();
            foreach (var line in lines)
            {
                await output.WriteLineAsync(TerminalText.Clean(line));
            }
        }
    }
}
