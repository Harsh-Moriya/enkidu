using System.CommandLine;
using System.Globalization;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary><c>enkidu timezone</c>: the time zone Enkidu reads and shows times in.</summary>
internal static class TimeZoneCommands
{
    public static Command Create(Installation installation, Func<TextWriter> openOutput)
    {
        var zone = new Argument<string?>("zone")
        {
            Description = "The time zone to keep, such as Europe/London or Asia/Kolkata.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var unset = new Option<bool>("--unset") { Description = "Keep the time zone of the computer Enkidu runs on again." };
        var command = new Command("timezone", "Show the time zone Enkidu keeps, or set it.") { zone, unset };
        command.SetAction(async (result, _) =>
        {
            var name = result.GetValue(zone);
            var back = result.GetValue(unset);
            if (name is not null && back)
            {
                throw new ServiceException("Give a time zone or --unset, not both.");
            }

            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var setting = name is not null || back
                ? await service.SetTimeZoneAsync(name, CancellationToken.None)
                : (await service.FindStatusAsync(CancellationToken.None))?.TimeZone
                    ?? throw new ServiceException("The running service is older than this setting. Restart it with: enkidu stop");
            await openOutput().WriteLineAsync(TerminalText.Clean(Line(setting, changed: name is not null)));
            return 0;
        });
        return command;
    }

    private static string Line(TimeZoneSetting setting, bool changed)
    {
        var zone = $"{setting.Id} (UTC{setting.Now.ToString("zzz", CultureInfo.InvariantCulture)})";
        return !setting.Set
            ? $"{zone}, the time zone of the computer Enkidu runs on. Set another with: enkidu timezone Europe/London"
            : changed
                ? $"Enkidu now keeps {setting.Id} time (UTC{setting.Now.ToString("zzz", CultureInfo.InvariantCulture)}). A task that names no time zone of its own runs by it."
                : $"{zone}, as you set it. Go back with: enkidu timezone --unset";
    }
}
