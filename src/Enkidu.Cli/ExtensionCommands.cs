using System.CommandLine;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>The command <c>enkidu extensions</c>, which lists what the service loaded from its extensions folder.</summary>
internal static class ExtensionCommands
{
    public static Command Create(Installation installation, Func<TextWriter> openOutput)
    {
        var extensions = new Command("extensions", "List the installed extensions, and why one is not loaded.");
        extensions.SetAction(async (_, cancellationToken) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, cancellationToken);
            var output = openOutput();
            foreach (var line in Lines(await service.GetExtensionsAsync(cancellationToken)).Select(TerminalText.Clean))
            {
                await output.WriteLineAsync(line);
            }

            return 0;
        });
        return extensions;
    }

    private static IEnumerable<string> Lines(ExtensionList list)
    {
        if (list.Items.Count == 0)
        {
            yield return $"No extensions. One is a folder in {list.Folder}.";
            yield break;
        }

        var width = list.Items.Max(extension => extension.Name.Length) + 2;
        foreach (var extension in list.Items)
        {
            yield return extension.Name.PadRight(width) + (extension.Problem ?? $"{extension.Version}  loaded");
            foreach (var line in extension.Lines)
            {
                yield return $"  {line.Label}: {line.Value}";
            }
        }
    }
}
