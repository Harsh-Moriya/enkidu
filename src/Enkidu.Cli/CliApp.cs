using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Enkidu.Contracts;

namespace Enkidu.Cli;

public static class CliApp
{
    // Longer than the time the service gives open requests when it shuts down.
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(40);

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public static async Task<int> RunAsync(string[] args, Installation installation)
    {
        try
        {
            switch (args)
            {
                case [] or ["chat"]:
                    await ChatAsync(installation);
                    return 0;

                case ["stop"]:
                    await StopAsync(installation);
                    return 0;

                case ["--version"]:
                    Console.WriteLine($"enkidu {ProductVersion.Current}");
                    return 0;

                default:
                    Console.Error.WriteLine("Usage: enkidu [chat] | enkidu serve | enkidu stop | enkidu --version");
                    return 1;
            }
        }
        // Problems the user can act on get a message rather than a stack trace.
        catch (Exception exception) when (exception is ServiceException or HttpRequestException or IOException
            or InvalidDataException or UnauthorizedAccessException or Win32Exception)
        {
            Console.Error.WriteLine($"enkidu: {exception.Message}");
            return 1;
        }
        // How the HTTP client reports a service that has gone quiet.
        catch (OperationCanceledException exception) when (exception.InnerException is TimeoutException)
        {
            Console.Error.WriteLine("enkidu: The service did not answer in time.");
            return 1;
        }
    }

    private static async Task ChatAsync(Installation installation)
    {
        using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
        await new ChatSession(service, OpenInput(), OpenOutput()).RunAsync(CancellationToken.None);
    }

    // A Windows console otherwise passes text through a legacy code page, which loses most characters.
    // Pipes and files carry UTF-8, whatever the console is set to.
    private static TextReader OpenInput()
    {
        if (Console.IsInputRedirected)
        {
            return new StreamReader(Console.OpenStandardInput(), Utf8);
        }

        if (OperatingSystem.IsWindows())
        {
            Console.InputEncoding = Encoding.Unicode;
        }

        return Console.In;
    }

    private static TextWriter OpenOutput()
    {
        if (Console.IsOutputRedirected)
        {
            return new StreamWriter(Console.OpenStandardOutput(), Utf8) { AutoFlush = true };
        }

        if (OperatingSystem.IsWindows())
        {
            Console.OutputEncoding = Encoding.Unicode;
        }

        return Console.Out;
    }

    private static async Task StopAsync(Installation installation)
    {
        using var service = new ServiceClient(installation.ReadEndpoint());
        if (await service.FindStatusAsync(CancellationToken.None) is not { } status)
        {
            Console.WriteLine("The enkidu service is not running.");
            return;
        }

        // Taken before asking it to stop, while the process id is sure to still mean the service.
        using var process = Process.GetProcessById(status.ProcessId);
        await service.StopServiceAsync(CancellationToken.None);
        // Waiting for the process, not just the reply, so that a new service can start straight away.
        using var deadline = new CancellationTokenSource(StopTimeout);
        try
        {
            await process.WaitForExitAsync(deadline.Token);
        }
        catch (OperationCanceledException)
        {
            throw new ServiceException($"The service accepted the request but is still running as process {status.ProcessId}.");
        }

        Console.WriteLine("The enkidu service has stopped.");
    }
}
