using System.Diagnostics;
using System.Runtime.InteropServices;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>Finds the running service, starting one in the background when nothing answers.</summary>
internal static class BackgroundService
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PollDelay = TimeSpan.FromMilliseconds(100);

    public static async Task<ServiceClient> ConnectAsync(
        Installation installation, TextWriter notices, CancellationToken cancellationToken)
    {
        if (installation.Remote is { } remote)
        {
            return await RemoteConnection.ConnectAsync(remote, notices, start: true, cancellationToken)
                ?? throw new ServiceException($"The service on {remote.Destination} did not answer.");
        }

        var configured = installation.ReadEndpoint();
        if (await TryConnectAsync(configured, installation.Home, notices, cancellationToken) is { } running)
        {
            if (configured.PendingPort is { } port)
            {
                await notices.WriteLineAsync(
                    $"The running service listens on port {configured.Address.Port}. Run `enkidu stop` for port {port} to take effect.");
            }

            return running;
        }

        if (installation.Moving?.Refusal() is { } moved)
        {
            throw new ServiceException(moved);
        }

        await notices.WriteLineAsync("Starting the enkidu service...");
        // Where the user turned on starting at login, systemd runs the service, and keeps it up.
        using var process = StartedThroughSystemd(installation) ? null : Start(installation.ServiceEnvironment);
        var waiting = Stopwatch.StartNew();
        while (waiting.Elapsed < StartTimeout)
        {
            await Task.Delay(PollDelay, cancellationToken);
            // Read again, because the first start creates the token. A service saves it before it listens,
            // so while there is none there is nothing to ask.
            var endpoint = installation.ReadEndpoint();
            if (endpoint.Token is not null && await TryConnectAsync(endpoint, installation.Home, notices, cancellationToken) is { } started)
            {
                return started;
            }

            // One that found the home folder taken, as when two commands start at once, left the start to the service
            // that holds it, which may have much further to go.
            if (process is { HasExited: true } && process.ExitCode != ServeExitCode.HomeInUse)
            {
                throw new ServiceException($"The service did not start. {await SaidAsync(process, cancellationToken)}");
            }
        }

        // Only a service that has ended has said all it will.
        var reason = process is { HasExited: true } ? $" {await SaidAsync(process, cancellationToken)}" : "";
        throw new ServiceException(
            $"The service did not answer within {StartTimeout.TotalSeconds:0} seconds.{reason} Its logs are in {installation.LogDirectory}.");
    }

    private static async Task<string> SaidAsync(Process service, CancellationToken cancellationToken) =>
        (await service.StandardError.ReadToEndAsync(cancellationToken)).Trim();

    // Only a unit that `enkidu startup on` would write for this install counts: another unit may serve another home folder.
    private static bool StartedThroughSystemd(Installation installation)
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        var unit = LinuxStartup.UnitText(
            Startup.Program(Environment.ProcessPath!, Environment.GetCommandLineArgs()), installation.ServiceEnvironment);
        if (!LinuxStartup.IsEnabledFor(LinuxStartup.UnitPath(Environment.GetEnvironmentVariable), unit, LinuxStartup.RunProgram))
        {
            return false;
        }

        LinuxStartup.Start(LinuxStartup.RunProgram);
        return true;
    }

    private static async Task<ServiceClient?> TryConnectAsync(
        ServiceEndpoint endpoint, string? home, TextWriter notices, CancellationToken cancellationToken)
    {
        var client = new ServiceClient(endpoint);
        if (await client.FindStatusAsync(cancellationToken) is not { } status)
        {
            client.Dispose();
            return null;
        }

        try
        {
            // First, so that nothing is said about stopping a service that is another home folder's.
            CheckHome(status, home, endpoint.Address);
            await CheckVersionAsync(status, notices, destination: null);
        }
        catch (ServiceException)
        {
            client.Dispose();
            throw;
        }

        return client;
    }

    /// <summary>
    /// Refuses a service that serves another home folder. Two homes left at the default port share it, and with the token
    /// in a folder of its own the one's service takes the other's requests.
    /// </summary>
    public static void CheckHome(ServiceStatus status, string? home, Uri address)
    {
        if (home is null || status.Home is not { } served)
        {
            return;
        }

        var paths = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(Path.TrimEndingDirectorySeparator(served), Path.TrimEndingDirectorySeparator(home), paths))
        {
            throw new ServiceException(
                $"The service at {address} serves the home folder {served}, not {home}. "
                + $"Give this one a port of its own, with service.port in {Path.Combine(home, "config.yaml")}.");
        }
    }

    /// <summary>Refuses a service this program cannot speak to, and says when it is another build.</summary>
    /// <param name="destination">The computer the service is on; null for this one.</param>
    public static async Task CheckVersionAsync(ServiceStatus status, TextWriter notices, string? destination)
    {
        // A service outlives the program that started it, so it may be older or newer than this one.
        if (status.ApiVersion != ApiV1.Version)
        {
            var remedy = destination is null
                ? "Run `enkidu stop`, then try again."
                : $"Install the same enkidu on {destination}, then run `enkidu --remote {destination} stop` and try again.";
            throw new ServiceException(
                $"The running service speaks version {status.ApiVersion} of the API and this enkidu version {ApiV1.Version}. {remedy}");
        }

        if (status.Version != ProductVersion.Current)
        {
            var stop = destination is null ? "enkidu stop" : $"enkidu --remote {destination} stop";
            await notices.WriteLineAsync(
                $"The running service is enkidu {status.Version} and this is {ProductVersion.Current}. Run `{stop}` to switch.");
        }
    }

    private static Process Start(IReadOnlyDictionary<string, string> environment)
    {
        var executable = Environment.ProcessPath!;
        // Under `dotnet enkidu.dll` the process is the shared host, which has to be told what to run.
        string[] serve = Path.GetFileNameWithoutExtension(executable) == "dotnet"
            ? [Environment.GetCommandLineArgs()[0], "serve"]
            : ["serve"];
        var start = OperatingSystem.IsWindows()
            ? new ProcessStartInfo(executable, serve)
            // A session of its own, so that signals aimed at this terminal, such as Ctrl+C, miss the service.
            : new ProcessStartInfo("setsid", [executable, .. serve]);
        // On Windows this gives the service a hidden console of its own, to the same end.
        start.CreateNoWindow = true;
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        // Not the caller's folder, which the service would otherwise keep in use for as long as it runs.
        start.WorkingDirectory = AppContext.BaseDirectory;
        foreach (var (name, value) in environment)
        {
            start.Environment[name] = value;
        }

        if (OperatingSystem.IsWindows())
        {
            KeepStandardHandlesFromChildren();
        }

        var process = Process.Start(start)!;
        process.StandardInput.Close();
        return process;
    }

    // Windows hands a child every inheritable handle, redirected or not. If this command's output is a pipe,
    // a service holding on to it would keep whoever reads the pipe waiting until the service exits.
    internal static void KeepStandardHandlesFromChildren()
    {
        const uint Inherit = 1;
        foreach (var standardHandle in (int[])[-10, -11, -12])
        {
            SetHandleInformation(GetStdHandle(standardHandle), Inherit, 0);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int standardHandle);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetHandleInformation(nint handle, uint mask, uint flags);
}
