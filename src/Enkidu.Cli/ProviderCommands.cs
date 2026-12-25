using System.CommandLine;
using System.Text;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>How a command talks to the person at the terminal.</summary>
/// <param name="Input">Where a key piped in is read from.</param>
/// <param name="ReadKey">Reads a key press without showing it; null when input is redirected, as then nobody can be asked.</param>
/// <param name="ReadLine">Reads the answer to a question.</param>
internal sealed record ProviderTerminal(TextReader Input, Func<ConsoleKeyInfo>? ReadKey, Func<string?> ReadLine);

/// <summary>The commands that set and remove the key of a provider, under <c>enkidu providers</c>.</summary>
internal static class ProviderCommands
{
    /// <param name="group">The command to hang them on.</param>
    /// <param name="installation">Where the service is.</param>
    /// <param name="openOutput">Gives where to write.</param>
    /// <param name="terminal">Where keys and answers come from.</param>
    public static void Add(Command group, Installation installation, Func<TextWriter> openOutput, ProviderTerminal terminal)
    {
        var addName = Provider("The provider to set the key of.");
        var fromInput = new Option<bool>("--key-stdin") { Description = "Read the key from standard input, for a script, instead of asking for it." };
        var replace = new Option<bool>("--yes") { Description = "Replace a key that is stored already without asking." };
        var add = new Command("add", "Set the key of a provider in secrets.env. It is asked for without being shown.") { addName, fromInput, replace };
        add.SetAction(async (result, _) =>
        {
            var name = result.GetValue(addName)!;
            var piped = result.GetValue(fromInput);
            if (!piped && terminal.ReadKey is null)
            {
                throw new ServiceException("The key is asked for without being shown, which needs a terminal. Add --key-stdin to pipe it in.");
            }

            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var output = openOutput();
            var listed = (await service.ListProvidersAsync(CancellationToken.None)).Items.FirstOrDefault(provider => provider.Name == name);
            var stored = listed?.KeySource == KeySources.File;
            if (stored && !result.GetValue(replace))
            {
                // The input is the key when it is piped, so there is nothing to answer a question with.
                if (piped)
                {
                    throw new ServiceException($"The key of {TerminalText.Clean(name)} is stored already. Add --yes to replace it.");
                }

                if (!await ConfirmAsync($"The key of {TerminalText.Clean(name)} is stored already. Replace it?", inputRedirected: false, terminal.ReadLine, output))
                {
                    return 1;
                }
            }

            string key;
            if (piped)
            {
                key = (await terminal.Input.ReadToEndAsync()).Trim();
            }
            else
            {
                await output.WriteAsync($"Key of {TerminalText.Clean(name)} (not shown): ");
                key = KeyEntry.ReadHidden(terminal.ReadKey!, output).Trim();
            }

            await service.ChangeProviderKeyAsync(name, key, CancellationToken.None);
            await output.WriteLineAsync($"The key of {TerminalText.Clean(name)} is stored in secrets.env. The service uses it from the next message.");

            // OpenRouter is what a chat uses until config.yaml says otherwise, and the other providers are used only by naming them there.
            if (listed is { Untried: true })
            {
                var provider = TerminalText.Clean(name);
                await output.WriteLineAsync(
                    $"Its models are listed by \"enkidu models\". To chat with one by default, set model.default to {provider}:<model> in config.yaml and restart the service. "
                    + $"Titles and summaries use model.cheap, or the model of the chat while the provider of that has no key.");
            }

            return 0;
        });

        var removeName = Provider("The provider to take the key of away.");
        var yes = new Option<bool>("--yes") { Description = "Remove without asking." };
        var remove = new Command("remove", "Take the key of a provider out of secrets.env.") { removeName, yes };
        remove.SetAction(async (result, _) =>
        {
            var name = result.GetValue(removeName)!;
            var output = openOutput();
            if (!result.GetValue(yes)
                && !await ConfirmAsync($"Remove the stored key of {TerminalText.Clean(name)} from secrets.env?", terminal.ReadKey is null, terminal.ReadLine, output))
            {
                return 1;
            }

            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            await service.ChangeProviderKeyAsync(name, null, CancellationToken.None);
            await output.WriteLineAsync($"The key of {TerminalText.Clean(name)} is removed.");
            return 0;
        });

        group.Subcommands.Add(add);
        group.Subcommands.Add(remove);
    }

    /// <summary>
    /// Standard input as text. A shell may put a byte order mark in front of what it pipes, as Windows PowerShell does when it is
    /// set to UTF-8, and a key that began with one would be refused as no key.
    /// </summary>
    public static TextReader ReadPiped(Stream standardInput) =>
        new StreamReader(standardInput, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), detectEncodingFromByteOrderMarks: true);

    private static Argument<string> Provider(string description) => new("provider") { Description = description };

    /// <summary>Asks a yes or no question, which only a yes answers with true.</summary>
    /// <exception cref="ServiceException">Nobody can be asked.</exception>
    internal static async Task<bool> ConfirmAsync(string question, bool inputRedirected, Func<string?> readLine, TextWriter output)
    {
        if (inputRedirected)
        {
            throw new ServiceException($"{question} There is no one to ask. Add --yes to go on anyway.");
        }

        await output.WriteAsync($"{question} [y/N] ");
        if (readLine()?.Trim().ToLowerInvariant() is "y" or "yes")
        {
            return true;
        }

        await output.WriteLineAsync("Nothing changed.");
        return false;
    }
}

/// <summary>Reads a secret typed at a terminal, which shows nothing of it.</summary>
internal static class KeyEntry
{
    /// <summary>Takes key presses up to Enter. Backspace takes the last one back, and keys with no character are ignored.</summary>
    public static string ReadHidden(Func<ConsoleKeyInfo> readKey, TextWriter output)
    {
        var typed = new StringBuilder();
        while (true)
        {
            var key = readKey();
            if (key.Key == ConsoleKey.Enter)
            {
                output.WriteLine();
                return typed.ToString();
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (typed.Length > 0)
                {
                    typed.Length--;
                }
            }
            else if (!char.IsControl(key.KeyChar))
            {
                typed.Append(key.KeyChar);
            }
        }
    }
}
