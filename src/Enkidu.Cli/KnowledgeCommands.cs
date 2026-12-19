using System.CommandLine;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>The commands under <c>enkidu knowledge</c>.</summary>
internal static class KnowledgeCommands
{
    public static Option<string?> SpaceOption() => new("--space")
    {
        Description = "Include the knowledge of this space: a name from \"enkidu spaces\".",
    };

    /// <summary>The id of the space with that name; null for none given.</summary>
    /// <exception cref="ServiceException">There is no such space.</exception>
    public static async Task<Guid?> SpaceIdAsync(ServiceClient service, string? name) =>
        name is null ? null : (await SpaceListing.FindAsync(service, name, CancellationToken.None)).Id;

    public static void Add(Command group, Installation installation, Func<TextWriter> openOutput)
    {
        var path = new Argument<string>("path") { Description = "The document, as listed, such as career/cv." };
        var space = SpaceOption();
        var show = new Command("show", "Show one document: what it says and when it was changed.") { path, space };
        show.SetAction(async (result, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var document = await service.GetKnowledgeAsync(
                result.GetValue(path)!, CancellationToken.None, await SpaceIdAsync(service, result.GetValue(space)));
            var output = openOutput();
            await output.WriteLineAsync(TerminalText.Clean($"{document.Info.Path}  {document.Info.Description}"));
            if (document.Info.Updated.Length > 0)
            {
                await output.WriteLineAsync($"Changed {document.Info.Updated}");
            }

            await output.WriteLineAsync();
            await output.WriteLineAsync(TerminalText.Clean(document.Text));
            return 0;
        });
        group.Subcommands.Add(show);

        var newPath = new Argument<string>("path") { Description = "Where it goes, such as career/cv: folders by topic, then the name." };
        var addSpace = WriteSpaceOption();
        var add = new Command("add", "Write a new document.") { newPath, addSpace };
        var addDescription = new Option<string?>("--description") { Description = "What it holds and when it matters, on one line.", Required = true };
        add.Options.Add(addDescription);
        var addText = TextOptions(add);
        add.SetAction((result, _) => RunAsync(
            result.GetValue(addSpace),
            (service, spaceId) => service.ChangeKnowledgeAsync(
                HttpMethod.Post,
                result.GetValue(newPath)!,
                new KnowledgeChange(result.GetValue(addDescription), addText(result) ?? throw Needs("--text or --file")),
                CancellationToken.None,
                spaceId)));

        var editPath = new Argument<string>("path") { Description = "The document to change." };
        var editSpace = WriteSpaceOption();
        var edit = new Command("edit", "Change a document's description, its text or both. Only what you name changes.") { editPath, editSpace };
        var editDescription = new Option<string?>("--description") { Description = "What it holds and when it matters, on one line." };
        edit.Options.Add(editDescription);
        var editText = TextOptions(edit);
        edit.SetAction((result, _) => RunAsync(
            result.GetValue(editSpace),
            (service, spaceId) => service.ChangeKnowledgeAsync(
                HttpMethod.Patch,
                result.GetValue(editPath)!,
                new KnowledgeChange(result.GetValue(editDescription), editText(result)),
                CancellationToken.None,
                spaceId)));

        var fromPath = new Argument<string>("path") { Description = "The document to move." };
        var toPath = new Argument<string>("to") { Description = "Its new path." };
        var moveSpace = WriteSpaceOption();
        var move = new Command("move", "Give a document another path in the same knowledge.") { fromPath, toPath, moveSpace };
        move.SetAction((result, _) => RunAsync(
            result.GetValue(moveSpace),
            (service, spaceId) => service.ChangeKnowledgeAsync(
                HttpMethod.Patch, result.GetValue(fromPath)!, new KnowledgeChange(To: result.GetValue(toPath)), CancellationToken.None, spaceId)));

        var retirePath = new Argument<string>("path") { Description = "The document to retire." };
        var retireSpace = WriteSpaceOption();
        var yes = new Option<bool>("--yes") { Description = "Retire without asking." };
        var retire = new Command("retire", "Take a document out of the knowledge. It is moved into removed/, not deleted.") { retirePath, retireSpace, yes };
        retire.SetAction(async (result, _) =>
        {
            if (!result.GetValue(yes) && !await TeamCommands.ConfirmRemovalAsync("knowledge document", result.GetValue(retirePath)!, "file", openOutput()))
            {
                return 1;
            }

            return await RunAsync(
            result.GetValue(retireSpace),
                (service, spaceId) => service.ChangeKnowledgeAsync(
                    HttpMethod.Delete, result.GetValue(retirePath)!, null, CancellationToken.None, spaceId));
        });

        var librarianSpace = WriteSpaceOption();
        var librarian = new Command(
            "librarian", "Make the weekly task that tidies the knowledge. It is held until you release it, and asks you about every change.")
        {
            librarianSpace,
        };
        librarian.SetAction((result, _) => RunAsync(
            result.GetValue(librarianSpace), (service, spaceId) => service.CreateLibrarianAsync(CancellationToken.None, spaceId)));

        group.Subcommands.Add(add);
        group.Subcommands.Add(edit);
        group.Subcommands.Add(move);
        group.Subcommands.Add(retire);
        group.Subcommands.Add(librarian);

        async Task<int> RunAsync(string? space, Func<ServiceClient, Guid?, Task<string>> change)
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var said = await change(service, await SpaceIdAsync(service, space));
            var output = openOutput();
            foreach (var line in said.Split('\n'))
            {
                await output.WriteLineAsync(TerminalText.Clean(line));
            }

            return 0;
        }
    }

    // A write goes to one knowledge, where a read adds the space's to what works everywhere.
    private static Option<string?> WriteSpaceOption() => new("--space")
    {
        Description = "Work on this space's knowledge: a name from \"enkidu spaces\". Without it, on the knowledge that works everywhere.",
    };

    // The text comes from the command line or from a file, as typing a document in a shell is awkward.
    internal static Func<ParseResult, string?> TextOptions(Command command)
    {
        var text = new Option<string?>("--text") { Description = "The text of the document." };
        var file = new Option<string?>("--file") { Description = "A file holding the text of the document." };
        command.Options.Add(text);
        command.Options.Add(file);
        return result => (result.GetValue(text), result.GetValue(file)) switch
        {
            (not null, not null) => throw new ServiceException("Give --text or --file, not both."),
            (var inline, null) => inline,
            (null, var path) => File.Exists(path) ? File.ReadAllText(path!) : throw new ServiceException($"There is no file {path}."),
        };
    }

    private static ServiceException Needs(string what) => new($"Give {what}.");
}
