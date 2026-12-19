using System.CommandLine;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>The commands <c>enkidu changes</c> and <c>enkidu undo</c>.</summary>
internal static class ChangeCommands
{
    public static Command Changes(Installation installation, Func<TextWriter> openOutput)
    {
        var changes = new Command("changes", "List what was changed in memory, knowledge, skills, agents and spaces, newest first, or show one change.");
        var space = KnowledgeCommands.SpaceOption();
        space.Description = "Only the changes to this space: a name from \"enkidu spaces\".";
        var kind = new Option<string?>("--kind") { Description = $"Only changes of this kind: {string.Join(", ", ChangeKinds.All)}." };
        var limit = new Option<int?>("--limit") { Description = "The most changes to list. The default is 50." };
        changes.Options.Add(space);
        changes.Options.Add(kind);
        changes.Options.Add(limit);
        changes.SetAction(async (result, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var spaceId = await KnowledgeCommands.SpaceIdAsync(service, result.GetValue(space));
            var listed = await service.ListChangesAsync(CancellationToken.None, result.GetValue(kind), spaceId, result.GetValue(limit));
            var output = openOutput();
            foreach (var line in ChangeListing.Lines(listed, TimeZoneInfo.Local))
            {
                await output.WriteLineAsync(line);
            }

            return 0;
        });

        var shown = new Argument<string>("id") { Description = "The change: its id, or the last characters of it as listed." };
        var show = new Command("show", "Show one change: where it came from and what it did to the files.") { shown };
        show.SetAction(async (result, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var found = await ChangeListing.FindAsync(service, result.GetValue(shown)!, CancellationToken.None);
            var output = openOutput();
            foreach (var line in ChangeListing.Details(await service.GetChangeAsync(found.Id, CancellationToken.None), TimeZoneInfo.Local))
            {
                await output.WriteLineAsync(line);
            }

            return 0;
        });
        changes.Subcommands.Add(show);
        return changes;
    }

    public static Command Undo(Installation installation, Func<TextWriter> openOutput)
    {
        var id = new Argument<string>("id") { Description = "The change to take back: its id, or the last characters of it as listed." };
        var yes = new Option<bool>("--yes") { Description = "Take it back without asking." };
        var undo = new Command(
            "undo", "Take back a change, if what it changed is still as it left it. Nothing is deleted: what it made is moved into removed/.")
        {
            id,
            yes,
        };
        undo.SetAction(async (result, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var found = await ChangeListing.FindAsync(service, result.GetValue(id)!, CancellationToken.None);
            var output = openOutput();
            if (!result.GetValue(yes))
            {
                if (Console.IsInputRedirected)
                {
                    throw new ServiceException("Undoing asks first, and there is no one to ask. Add --yes to undo anyway.");
                }

                foreach (var line in ChangeListing.Details(await service.GetChangeAsync(found.Id, CancellationToken.None), TimeZoneInfo.Local))
                {
                    await output.WriteLineAsync(line);
                }

                await output.WriteAsync("\nTake this back? [y/N] ");
                if (Console.ReadLine()?.Trim().ToLowerInvariant() is not ("y" or "yes"))
                {
                    return 1;
                }
            }

            foreach (var line in (await service.UndoChangeAsync(found.Id, CancellationToken.None)).Split('\n'))
            {
                await output.WriteLineAsync(TerminalText.Clean(line));
            }

            return 0;
        });
        return undo;
    }
}
