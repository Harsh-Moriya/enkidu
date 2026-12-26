using System.CommandLine;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>The commands for the Telegram bot, under <c>enkidu telegram</c>.</summary>
internal static class TelegramCommands
{
    public static Command Create(Installation installation, Func<TextWriter> openOutput, ProviderTerminal terminal)
    {
        var group = new Command("telegram", "Show the Telegram bot, or set it up, pair a chat with it or switch it off.");
        group.SetAction(async (_, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            await SayAsync(Lines(await service.GetTelegramAsync(CancellationToken.None), service.Zone), openOutput());
            return 0;
        });

        var fromInput = new Option<bool>("--token-stdin") { Description = "Read the token from standard input, for a script, instead of asking for it." };
        var setup = new Command("setup", "Store the token of a bot from BotFather, and pair the chat you will talk to it from. The token is asked for without being shown.")
        {
            fromInput,
        };
        setup.SetAction(async (result, _) =>
        {
            var piped = result.GetValue(fromInput);
            if (!piped && terminal.ReadKey is null)
            {
                throw new ServiceException("The token is asked for without being shown, which needs a terminal. Add --token-stdin to pipe it in.");
            }

            var output = openOutput();
            string token;
            if (piped)
            {
                token = (await terminal.Input.ReadToEndAsync()).Trim();
            }
            else
            {
                await output.WriteAsync("Bot token from BotFather (not shown): ");
                token = KeyEntry.ReadHidden(terminal.ReadKey!, output).Trim();
            }

            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var status = await service.SetTelegramTokenAsync(token, CancellationToken.None);
            await output.WriteLineAsync($"The token is stored in secrets.env. The bot is @{TerminalText.Clean(status.Bot ?? "")}.");
            if (status.Paired)
            {
                await output.WriteLineAsync("A chat is paired already. Run `enkidu telegram pair` to pair another one.");
                return 0;
            }

            await SayAsync(Lines(await service.StartTelegramPairingAsync(CancellationToken.None), service.Zone), output);
            return 0;
        });

        var pair = new Command("pair", "Make a code to pair a chat with the bot. The chat that sends it takes the place of the one that is paired.");
        pair.SetAction(async (_, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            await SayAsync(Lines(await service.StartTelegramPairingAsync(CancellationToken.None), service.Zone), openOutput());
            return 0;
        });

        var yes = new Option<bool>("--yes") { Description = "Switch it off without asking." };
        var off = new Command("off", "Take the bot's token out of secrets.env and forget the paired chat.") { yes };
        off.SetAction(async (result, _) =>
        {
            var output = openOutput();
            if (!result.GetValue(yes))
            {
                if (terminal.ReadKey is null)
                {
                    throw new ServiceException("Switch the bot off? There is no one to ask. Add --yes to go on anyway.");
                }

                await output.WriteAsync("Remove the bot's token and forget the paired chat? [y/N] ");
                if (terminal.ReadLine()?.Trim().ToLowerInvariant() is not ("y" or "yes"))
                {
                    await output.WriteLineAsync("Nothing changed.");
                    return 1;
                }
            }

            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            await service.RemoveTelegramAsync(CancellationToken.None);
            await output.WriteLineAsync("The Telegram bot is switched off. Its token and the paired chat are forgotten.");
            return 0;
        });

        group.Subcommands.Add(setup);
        group.Subcommands.Add(pair);
        group.Subcommands.Add(off);
        return group;
    }

    /// <summary>What to tell the user of the bot: whether it is set up and paired, how to pair, and what is wrong.</summary>
    public static IEnumerable<string> Lines(TelegramStatus status, TimeZoneInfo? zone = null)
    {
        if (!status.Configured)
        {
            yield return "Telegram is not set up. Run `enkidu telegram setup` to connect a bot.";
            yield break;
        }

        var where = status.Source == KeySources.Environment ? "the service's environment" : "secrets.env";
        yield return status.Bot is { } bot
            ? $"The bot is @{TerminalText.Clean(bot)}, with its token in {where}."
            : $"A bot token is set in {where}, and the bot has not been reached yet.";
        yield return status.Paired
            ? "A chat is paired, and is the only one the bot answers."
            : "No chat is paired. Run `enkidu telegram pair` to pair one.";
        if (status.Pairing is { } pairing)
        {
            yield return
                $"To pair, send /pair {pairing.Code} to the bot from a private chat before {TimeZoneInfo.ConvertTime(pairing.ExpiresAt, zone ?? TimeZoneInfo.Local):HH:mm}. "
                + "The chat that sends it is the only one the bot will answer.";
        }

        if (status.Problem is { } problem)
        {
            yield return $"Problem: {TerminalText.Clean(problem)}";
        }
    }

    private static async Task SayAsync(IEnumerable<string> lines, TextWriter output)
    {
        foreach (var line in lines)
        {
            await output.WriteLineAsync(line);
        }
    }
}
