using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>
/// Reaches the service on another computer over ssh: asks it where it listens, then forwards a port of this computer to
/// that one for as long as the client that was returned lives. Only the system's ssh is used, with the person's own keys.
/// </summary>
internal static partial class RemoteConnection
{
    // Longer than a command over there may take, such as the wait of its stop for the service to end.
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ForwardTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PollDelay = TimeSpan.FromMilliseconds(100);

    // Nothing here can answer a question ssh asks, such as a password or an unknown host, and a hang is worse than an error.
    private static readonly string[] Options = ["-o", "BatchMode=yes", "-o", "ConnectTimeout=10"];

    /// <param name="start">Whether to have the service started over there when it is not running.</param>
    /// <returns>The client, or null when the service is not running and was not to be started.</returns>
    /// <exception cref="ServiceException">ssh failed, or the service is not one this program can speak to.</exception>
    public static async Task<ServiceClient?> ConnectAsync(
        RemoteTarget remote, TextWriter notices, bool start, CancellationToken cancellationToken)
    {
        Check(remote);
        if ((await FindEndpointAsync(remote, notices, start, cancellationToken)).Endpoint is not { } endpoint)
        {
            return null;
        }

        var port = FreePort();
        var tunnel = new Tunnel(remote.Destination, port, endpoint.Port);
        var client = new ServiceClient(new ServiceEndpoint(new Uri($"http://127.0.0.1:{port}"), endpoint.Token), carrier: tunnel);
        try
        {
            var waiting = Stopwatch.StartNew();
            ServiceStatus? status;
            while ((status = await client.FindStatusAsync(cancellationToken)) is null)
            {
                if (tunnel.HasExited || waiting.Elapsed > ForwardTimeout)
                {
                    throw new ServiceException(
                        $"ssh could not forward a port to the service on {remote.Destination}. {tunnel.Errors}".TrimEnd());
                }

                await Task.Delay(PollDelay, cancellationToken);
            }

            await BackgroundService.CheckVersionAsync(status, notices, remote.Destination);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Stops the service over there with that computer's own <c>stop</c>, which returns once the service's process is gone.
    /// Through a forwarded port the service can only be seen to stop listening, and it still has its database to close then.
    /// </summary>
    /// <returns>False when no service was running.</returns>
    /// <exception cref="ServiceException">ssh failed, or the service over there did not stop.</exception>
    public static async Task<bool> StopAsync(RemoteTarget remote, TextWriter notices, CancellationToken cancellationToken)
    {
        Check(remote);
        var (endpoint, program) = await FindEndpointAsync(remote, notices, start: false, cancellationToken);
        if (endpoint is null)
        {
            return false;
        }

        await RunAsync(remote, program, ["stop"], notices, cancellationToken);
        return true;
    }

    /// <summary>Whether the destination and the program are safe to hand to ssh, which gives the program to a shell over there.</summary>
    private static void Check(RemoteTarget remote)
    {
        if (!Destination().IsMatch(remote.Destination) || remote.Destination.StartsWith('-'))
        {
            throw new ServiceException(
                $"\"{remote.Destination}\" is not something ssh can reach. Give a host name, user@host, or a name from your ssh config.");
        }

        if (!Program().IsMatch(remote.Program))
        {
            throw new ServiceException(
                $"\"{remote.Program}\" is not a plain path. Give the program as a name or path of letters, digits and . _ / ~ - + only.");
        }
    }

    // Where the install script puts enkidu. A command run over ssh gets a shorter path than a login does, and that often leaves it out.
    private const string InstalledProgram = "~/.local/bin/enkidu";

    /// <returns>Where the service listens, null when it is not running, and the program that said so.</returns>
    private static async Task<(RemoteEndpoint? Endpoint, string Program)> FindEndpointAsync(
        RemoteTarget remote, TextWriter notices, bool start, CancellationToken cancellationToken)
    {
        // Only a program nobody named is a guess, so only then is the install script's folder tried as well.
        var guessed = remote.Program == "enkidu";
        try
        {
            return (await RunEndpointAsync(remote, remote.Program, notices, start, cancellationToken), remote.Program);
        }
        catch (ProgramNotFoundException) when (guessed)
        {
        }
        catch (ProgramNotFoundException missing)
        {
            throw NotFound(remote, missing.Said, tried: "");
        }

        try
        {
            return (await RunEndpointAsync(remote, InstalledProgram, notices, start, cancellationToken), InstalledProgram);
        }
        catch (ProgramNotFoundException missing)
        {
            throw NotFound(remote, missing.Said, tried: $", on the path or at {InstalledProgram}");
        }
    }

    private static ServiceException NotFound(RemoteTarget remote, string said, string tried) =>
        new($"enkidu was not found on {remote.Destination}{tried}. Put it on the path there, or say where it is with --remote-program. {said}".TrimEnd());

    private static async Task<RemoteEndpoint?> RunEndpointAsync(
        RemoteTarget remote, string program, TextWriter notices, bool start, CancellationToken cancellationToken)
    {
        string[] command = start ? [RemoteCommand.Name] : [RemoteCommand.Name, RemoteCommand.NoStart];
        var output = await RunAsync(remote, program, command, notices, cancellationToken);

        // A login script may have printed before, so the answer is the last line that looks like one.
        var line = output.Split('\n', StringSplitOptions.TrimEntries).LastOrDefault(text => text.StartsWith('{'));
        if (line is null)
        {
            return start
                ? throw new ServiceException($"{remote.Destination} did not say where its service is. Is enkidu there the same version as this?")
                : null;
        }

        try
        {
            return JsonSerializer.Deserialize(line, RemoteJsonContext.Default.RemoteEndpoint)
                ?? throw new ServiceException($"{remote.Destination} did not say where its service is.");
        }
        catch (JsonException)
        {
            throw new ServiceException($"{remote.Destination} did not say where its service is. Is enkidu there the same version as this?");
        }
    }

    /// <summary>Runs one enkidu command over there to its end.</summary>
    /// <returns>What it wrote; what it said beside that has gone to <paramref name="notices"/>.</returns>
    private static async Task<string> RunAsync(
        RemoteTarget remote, string program, string[] command, TextWriter notices, CancellationToken cancellationToken)
    {
        using var process = Start([.. Options, remote.Destination, program, .. command]);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(CommandTimeout);
        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await process.WaitForExitAsync(deadline.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            process.Kill();
            throw new ServiceException($"{remote.Destination} did not answer within {CommandTimeout.TotalSeconds:0} seconds.");
        }

        var said = (await errors).Trim();
        if (process.ExitCode != 0)
        {
            throw process.ExitCode == 127
                ? new ProgramNotFoundException(said)
                : new ServiceException($"ssh to {remote.Destination} failed with exit code {process.ExitCode}. {said}".TrimEnd());
        }

        // What the service said while it started over there, such as that it was starting.
        if (said.Length > 0)
        {
            await notices.WriteLineAsync(said);
        }

        return await output;
    }

    private static Process Start(IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo("ssh")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        // As for the service: a tunnel left behind must not hold what this command's output goes to.
        if (OperatingSystem.IsWindows())
        {
            BackgroundService.KeepStandardHandlesFromChildren();
        }

        try
        {
            var process = Process.Start(start)!;
            // Left open, ssh would take what is typed into this program, such as a piped chat.
            process.StandardInput.Close();
            return process;
        }
        catch (Win32Exception)
        {
            throw new ServiceException("enkidu reaches another computer through the ssh program, and none was found. Install OpenSSH first.");
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    [GeneratedRegex(@"^[A-Za-z0-9@._:%\[\]-]+$")]
    private static partial Regex Destination();

    [GeneratedRegex(@"^[A-Za-z0-9_./~+-]+$")]
    private static partial Regex Program();

    private sealed class ProgramNotFoundException(string said) : Exception
    {
        public string Said { get; } = said;
    }

    // An ssh that forwards a port and runs nothing, and ends with this program.
    private sealed class Tunnel : IDisposable
    {
        private const int MostErrors = 2000;

        private readonly Process _process;
        private readonly StringBuilder _errors = new();

        public Tunnel(string destination, int localPort, int remotePort)
        {
            _process = Start([
                "-N", "-T", .. Options,
                "-o", "ExitOnForwardFailure=yes", "-o", "ServerAliveInterval=15", "-o", "ServerAliveCountMax=3",
                "-L", $"127.0.0.1:{localPort}:127.0.0.1:{remotePort}", destination,
            ]);
            _process.ErrorDataReceived += (_, received) =>
            {
                lock (_errors)
                {
                    if (received.Data is not null && _errors.Length < MostErrors)
                    {
                        _errors.AppendLine(received.Data);
                    }
                }
            };
            _process.BeginErrorReadLine();
        }

        public bool HasExited => _process.HasExited;

        public string Errors
        {
            get
            {
                lock (_errors)
                {
                    return _errors.ToString().Trim();
                }
            }
        }

        public void Dispose()
        {
            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill();
                    _process.WaitForExit(TimeSpan.FromSeconds(2));
                }
            }
            // It ended between the check and the kill, which is what was wanted.
            catch (InvalidOperationException)
            {
            }

            _process.Dispose();
        }
    }
}
