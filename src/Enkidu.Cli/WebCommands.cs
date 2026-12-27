using System.CommandLine;
using System.Globalization;
using Enkidu.Client;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary><c>enkidu web</c>: the web app, and the devices that sign in to it.</summary>
internal static class WebCommands
{
    /// <param name="restart">Stops the service and starts it again, which is when a new address applies.</param>
    public static Command Create(Installation installation, Func<TextWriter> openOutput, Func<Task> restart)
    {
        async Task<int> RunAsync(Func<ServiceClient, TextWriter, Task<bool>> act)
        {
            var output = openOutput();
            bool changed;
            using (var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None))
            {
                changed = await act(service, output);
            }

            if (changed)
            {
                await output.WriteLineAsync("Restarting the service so that this applies. A reply in progress is stopped.");
                await restart();
            }

            return 0;
        }

        var domain = new Argument<string>("domain") { Description = "The name the browser will use, such as app.example.com." };
        var port = new Option<int?>("--port") { Description = $"The port on this computer to listen on. The default is 47319." };
        var on = new Command("on", "Serve the web app at a domain name.") { domain, port };
        on.SetAction((result, _) => RunAsync(async (service, output) =>
        {
            var before = await service.GetWebAsync(CancellationToken.None);
            var state = await service.SetWebAsync(result.GetValue(domain)!, result.GetValue(port), CancellationToken.None);
            await WriteAsync(output, OnLines(before, state));
            return true;
        }));

        var off = new Command("off", "Stop serving the web app.");
        off.SetAction((_, _) => RunAsync(async (service, output) =>
        {
            if ((await service.GetWebAsync(CancellationToken.None)).Url is null)
            {
                await output.WriteLineAsync("The web app is already off.");
                return false;
            }

            await service.TurnWebOffAsync(CancellationToken.None);
            await output.WriteLineAsync("The web app is off. Its devices are kept for when it is on again.");
            return true;
        }));

        var status = new Command("status", "Show where the web app is served.");
        status.SetAction((_, _) => RunAsync(async (service, output) =>
        {
            var state = await service.GetWebAsync(CancellationToken.None);
            await WriteAsync(output, state.Url is null
                ? ["The web app is off. Turn it on with: enkidu web on <domain>"]
                : [$"The web app is served at {state.Url}, from port {state.Port} of this computer.", $"Devices: {state.Devices.Count}"]);
            return false;
        }));

        var pair = new Command("pair", "Make the code that adds a device.");
        pair.SetAction((_, _) => RunAsync(async (service, output) =>
        {
            var code = await service.MakeWebPairingCodeAsync(CancellationToken.None);
            var minutes = Math.Max(1, (int)Math.Round((code.ExpiresAt - DateTimeOffset.UtcNow).TotalMinutes));
            await WriteAsync(output,
            [
                $"On the new device, open {code.Url} and type this code:",
                "",
                $"    {code.Code}",
                "",
                $"It works once, for {minutes} minutes.",
            ]);
            return false;
        }));

        var devices = new Command("devices", "List the devices that can sign in.");
        devices.SetAction((_, _) => RunAsync(async (service, output) =>
        {
            var found = (await service.GetWebAsync(CancellationToken.None)).Devices;
            await WriteAsync(output, found.Count == 0
                ? ["No device has been added. Add one with: enkidu web pair"]
                : found.Select(device => $"{device.Name}  added {Time(service, device.AddedAt)}, last used {Time(service, device.LastUsedAt)}"));
            return false;
        }));

        var name = new Argument<string>("name") { Description = "The device's name, as `enkidu web devices` lists it." };
        var remove = new Command("remove", "Remove a device and sign it out.") { name };
        remove.SetAction((result, _) => RunAsync(async (service, output) =>
        {
            await service.RemoveWebDeviceAsync(result.GetValue(name)!, CancellationToken.None);
            await output.WriteLineAsync(TerminalText.Clean($"{result.GetValue(name)} was removed and is signed out."));
            return false;
        }));

        return new Command("web", "Use Enkidu from a browser.") { on, off, status, pair, devices, remove };
    }

    private static IEnumerable<string> OnLines(WebState before, WebState state)
    {
        yield return $"The web app will be served at {state.Url}, from port {state.Port} of this computer.";
        if (before.Url is not null && before.Url != state.Url && state.Devices.Count > 0)
        {
            yield return "Passkeys belong to the address they were made for, so the devices added before have to be added again.";
        }

        if (!state.Url!.StartsWith("http://", StringComparison.Ordinal))
        {
            yield return $"Point the name at this server and have HTTPS there forward to 127.0.0.1:{state.Port}.";
        }

        yield return "Add a device with: enkidu web pair";
    }

    private static string Time(ServiceClient service, DateTimeOffset at) =>
        TimeZoneInfo.ConvertTime(at, service.Zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static async Task WriteAsync(TextWriter output, IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            await output.WriteLineAsync(TerminalText.Clean(line));
        }
    }
}
