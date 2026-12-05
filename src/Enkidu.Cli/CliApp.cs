using System.CommandLine;
using System.CommandLine.Invocation;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Enkidu.Contracts;
using Spectre.Console;

namespace Enkidu.Cli;

public static class CliApp
{
    // Longer than the time the service gives open requests when it shuts down.
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(40);

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <param name="args">The command line.</param>
    /// <param name="installation">What this install is configured with.</param>
    /// <param name="serve">Runs the service in the foreground. The CLI itself cannot reach it.</param>
    public static async Task<int> RunAsync(string[] args, Installation installation, Func<Task<int>> serve)
    {
        try
        {
            return await Commands(installation, serve).Parse(args).InvokeAsync(new InvocationConfiguration
            {
                // Failures are reported below.
                EnableDefaultExceptionHandler = false,
                // Ctrl+C and termination signals are left to the console and to the service's own host.
                ProcessTerminationTimeout = null,
            });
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

    private static RootCommand Commands(Installation installation, Func<Task<int>> serve)
    {
        Task<int> Chat(ParseResult result, CancellationToken cancellationToken) => ChatAsync(installation);

        var chat = new Command("chat", "Chat in a new conversation. This is what enkidu does by itself.");
        chat.SetAction(Chat);
        var background = new Command("serve", "Run the service in the foreground.");
        background.SetAction((_, _) => serve());
        var stop = new Command("stop", "Stop the running service.");
        stop.SetAction((_, _) => StopAsync(installation));

        var root = new RootCommand("A personal agent you run yourself.") { chat, background, stop };
        root.SetAction(Chat);
        root.Options.OfType<VersionOption>().Single().Action = new ShowVersion();
        return root;
    }

    private static async Task<int> ChatAsync(Installation installation)
    {
        using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
        var input = OpenInput();
        var output = OpenOutput();
        // Set up after the output, whose encoding it takes over.
        var screen = new ChatScreen(output, Console.IsOutputRedirected ? null : AnsiConsole.Console);
        // The line editor needs a terminal on both sides.
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            await ChatSessionAsync(ChatInput.Lines(input, screen), ChatInput.Answers(input, screen));
        }
        else
        {
            await using var editor = new LineEditor();
            await ChatSessionAsync(editor.ReadAsync, editor.AnswerAsync);
        }
        return 0;

        Task ChatSessionAsync(ReadEntry read, ReadAnswer answer) =>
            new ChatSession(service, Environment.CurrentDirectory, read, answer, screen).RunAsync(CancellationToken.None);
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

    private static async Task<int> StopAsync(Installation installation)
    {
        using var service = new ServiceClient(installation.ReadEndpoint());
        if (await service.FindStatusAsync(CancellationToken.None) is not { } status)
        {
            Console.WriteLine("The enkidu service is not running.");
            return 0;
        }

        // Taken before asking it to stop, while the process id is sure to still mean the service.
        using (var process = FindProcess(status.ProcessId))
        {
            if (process is not null)
            {
                await StopProcessAsync(service, process);
            }
        }

        Console.WriteLine("The enkidu service has stopped.");
        return 0;
    }

    // The service can end by other means between any two of these steps, which is what was asked for anyway.
    private static Process? FindProcess(int id)
    {
        try
        {
            return Process.GetProcessById(id);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static async Task StopProcessAsync(ServiceClient service, Process process)
    {
        try
        {
            await service.StopServiceAsync(CancellationToken.None);
        }
        // No answer: it may be on its way out already, which the wait below settles.
        catch (Exception exception) when (exception is HttpRequestException
            or OperationCanceledException { InnerException: TimeoutException })
        {
        }

        // Waiting for the process, not just the reply, so that a new service can start straight away.
        using var deadline = new CancellationTokenSource(StopTimeout);
        try
        {
            await process.WaitForExitAsync(deadline.Token);
        }
        catch (OperationCanceledException)
        {
            throw new ServiceException($"The service did not stop and is still running as process {process.Id}.");
        }
    }

    // The built-in version option prints the number alone.
    private sealed class ShowVersion : SynchronousCommandLineAction
    {
        public override int Invoke(ParseResult parseResult)
        {
            parseResult.InvocationConfiguration.Output.WriteLine($"enkidu {ProductVersion.Current}");
            return 0;
        }
    }
}
