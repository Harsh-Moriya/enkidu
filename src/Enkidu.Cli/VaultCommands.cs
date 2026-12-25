using System.CommandLine;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary><c>enkidu vault</c>: the sign-ins stored in the vault. Their passwords go in and are never shown again.</summary>
internal static class VaultCommands
{
    /// <param name="installation">Where the service is.</param>
    /// <param name="openOutput">Gives where to write.</param>
    /// <param name="terminal">Where passwords and answers come from.</param>
    public static Command Create(Installation installation, Func<TextWriter> openOutput, ProviderTerminal terminal)
    {
        var vault = new Command("vault", "List the sign-ins stored in the vault, or add and remove them.");
        vault.SetAction(async (_, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var output = openOutput();
            var entries = (await service.ListVaultAsync(CancellationToken.None)).Items;
            if (entries.Count == 0)
            {
                await output.WriteLineAsync("The vault is empty. Add a sign-in with: enkidu vault add <name>");
                return 0;
            }

            foreach (var entry in entries)
            {
                await output.WriteLineAsync(TerminalText.Clean($"{entry.Name}  {entry.Site}  {entry.Username}"));
            }

            return 0;
        });

        var addName = Name("What to call the entry: lowercase letters, digits and hyphens.");
        var site = new Option<string?>("--site") { Description = "The only address the password is for, such as https://github.com." };
        var username = new Option<string?>("--username") { Description = "Who signs in." };
        var fromInput = new Option<bool>("--password-stdin") { Description = "Read the password from standard input, for a script, instead of asking for it." };
        var replace = new Option<bool>("--yes") { Description = "Replace an entry that is stored already without asking." };
        var add = new Command("add", "Store a sign-in. The password is asked for without being shown.") { addName, site, username, fromInput, replace };
        add.SetAction(async (result, _) =>
        {
            var name = result.GetValue(addName)!;
            var (address, who) = (result.GetValue(site), result.GetValue(username));
            var piped = result.GetValue(fromInput);
            if (!piped && terminal.ReadKey is null)
            {
                throw new ServiceException("The password is asked for without being shown, which needs a terminal. Add --password-stdin to pipe it in.");
            }

            // The input is the password when it is piped, so there is nothing to answer a question with.
            if (piped && (address is null || who is null))
            {
                throw new ServiceException("With the password piped in, give --site and --username as well.");
            }

            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var output = openOutput();
            var stored = (await service.ListVaultAsync(CancellationToken.None)).Items.Any(entry => entry.Name == name);
            if (stored && !result.GetValue(replace))
            {
                if (piped)
                {
                    throw new ServiceException($"The vault entry \"{TerminalText.Clean(name)}\" is stored already. Add --yes to replace it.");
                }

                if (!await ProviderCommands.ConfirmAsync(
                    $"The vault entry \"{TerminalText.Clean(name)}\" is stored already. Replace it?", inputRedirected: false, terminal.ReadLine, output))
                {
                    return 1;
                }
            }

            address ??= await AskAsync("Site (such as https://github.com): ", terminal, output);
            who ??= await AskAsync("Username: ", terminal, output);
            string password;
            if (piped)
            {
                // Only the line's end is not part of it: a password may begin or end with a space.
                password = (await terminal.Input.ReadToEndAsync()).TrimEnd('\r', '\n');
            }
            else
            {
                await output.WriteAsync("Password (not shown): ");
                password = KeyEntry.ReadHidden(terminal.ReadKey!, output);
            }

            var saved = await service.SetVaultEntryAsync(name, new SetVaultEntryRequest(address, who, password), CancellationToken.None);
            await output.WriteLineAsync(TerminalText.Clean($"The vault entry \"{saved.Name}\" is stored for {saved.Site}."));
            return 0;
        });

        var removeName = Name("The entry to remove.");
        var yes = new Option<bool>("--yes") { Description = "Remove without asking." };
        var remove = new Command("remove", "Take a sign-in out of the vault.") { removeName, yes };
        remove.SetAction(async (result, _) =>
        {
            var name = result.GetValue(removeName)!;
            var output = openOutput();
            if (!result.GetValue(yes)
                && !await ProviderCommands.ConfirmAsync(
                    $"Remove the vault entry \"{TerminalText.Clean(name)}\"?", terminal.ReadKey is null, terminal.ReadLine, output))
            {
                return 1;
            }

            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            await service.RemoveVaultEntryAsync(name, CancellationToken.None);
            await output.WriteLineAsync($"The vault entry \"{TerminalText.Clean(name)}\" is removed.");
            return 0;
        });

        vault.Subcommands.Add(add);
        vault.Subcommands.Add(remove);
        return vault;
    }

    private static Argument<string> Name(string description) => new("name") { Description = description };

    private static async Task<string> AskAsync(string question, ProviderTerminal terminal, TextWriter output)
    {
        await output.WriteAsync(question);
        return terminal.ReadLine()?.Trim() ?? "";
    }
}
