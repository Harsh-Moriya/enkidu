using System.CommandLine;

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
    }
}
