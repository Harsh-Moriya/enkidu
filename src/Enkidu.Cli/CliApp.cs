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
        var chatResume = ResumeOption();
        var rootResume = ResumeOption();
        Task<int> Chat(ParseResult result, Option<string?> resume) =>
            ChatAsync(installation, result.GetResult(resume) is null ? null : result.GetValue(resume) ?? "");

        var chat = new Command("chat", "Chat in a new conversation, or carry on with an earlier one. This is what enkidu does by itself.")
        {
            chatResume,
        };
        chat.SetAction((result, _) => Chat(result, chatResume));
        var background = new Command("serve", "Run the service in the foreground.");
        background.SetAction((_, _) => serve());
        var stop = new Command("stop", "Stop the running service.");
        stop.SetAction((_, _) => StopAsync(installation));

        var root = new RootCommand("A personal agent you run yourself.") { chat, Chats(installation), background, stop, rootResume };
        root.SetAction((result, _) => Chat(result, rootResume));
        root.Options.OfType<VersionOption>().Single().Action = new ShowVersion();
        return root;
    }

    private static Option<string?> ResumeOption() => new("--resume")
    {
        Description = "Carry on with an earlier chat: the id from \"enkidu chats list\", or the latest chat when none is given.",
        Arity = ArgumentArity.ZeroOrOne,
    };

    private static Command Chats(Installation installation)
    {
        var chats = new Command("chats", "List, search, rename, archive, delete and export earlier chats.");

        var archived = new Option<bool>("--archived") { Description = "Show only archived chats." };
        var all = new Option<bool>("--all") { Description = "Show archived chats as well." };
        var limit = new Option<int>("--limit") { Description = "The most chats to show.", DefaultValueFactory = _ => 50 };
        limit.Validators.Add(result =>
        {
            if (result.GetValue(limit) is < 1 or > 1000)
            {
                result.AddError("--limit must be from 1 to 1000.");
            }
        });
        var list = new Command("list", "List chats, most recently active first.") { archived, all, limit };
        list.SetAction((result, _) => ListChatsAsync(
            installation, ArchiveFilter(result.GetValue(archived), result.GetValue(all)), query: null, result.GetValue(limit)));

        var words = new Argument<string[]>("words") { Description = "What to look for, in what was said and in titles.", Arity = ArgumentArity.OneOrMore };
        var search = new Command("search", "Find chats by words in them.") { words, archived, all, limit };
        search.SetAction((result, _) => ListChatsAsync(
            installation,
            ArchiveFilter(result.GetValue(archived), result.GetValue(all)),
            string.Join(' ', result.GetValue(words)!),
            result.GetValue(limit)));

        Argument<string> Id() => new("id") { Description = "The id from the list, or the last characters of it." };

        var renameId = Id();
        var title = new Argument<string[]>("title") { Description = "The new title.", Arity = ArgumentArity.OneOrMore };
        var rename = new Command("rename", "Give a chat a new title.") { renameId, title };
        rename.SetAction((result, _) => ChangeChatAsync(
            installation,
            result.GetValue(renameId)!,
            new UpdateConversationRequest(Title: string.Join(' ', result.GetValue(title)!)),
            summary => $"Renamed to \"{summary.Title}\"."));

        var archiveId = Id();
        var archive = new Command("archive", "Hide a chat from the list. It can still be found with --archived.") { archiveId };
        archive.SetAction((result, _) => ChangeChatAsync(
            installation, result.GetValue(archiveId)!, new UpdateConversationRequest(Archived: true), summary => $"Archived {Name(summary)}."));

        var unarchiveId = Id();
        var unarchive = new Command("unarchive", "Bring an archived chat back to the list.") { unarchiveId };
        unarchive.SetAction((result, _) => ChangeChatAsync(
            installation, result.GetValue(unarchiveId)!, new UpdateConversationRequest(Archived: false), summary => $"Brought back {Name(summary)}."));

        var deleteId = Id();
        var yes = new Option<bool>("--yes") { Description = "Delete without asking." };
        var delete = new Command("delete", "Delete a chat and everything in it for good.") { deleteId, yes };
        delete.SetAction((result, _) => DeleteChatAsync(installation, result.GetValue(deleteId)!, result.GetValue(yes)));

        var exportId = Id();
        var output = new Option<string?>("--output") { Description = "Write to this file, which must not exist, instead of to the screen." };
        var export = new Command("export", "Write a chat as a Markdown document.") { exportId, output };
        export.SetAction((result, _) => ExportChatAsync(installation, result.GetValue(exportId)!, result.GetValue(output)));

        foreach (var command in new[] { list, search, rename, archive, unarchive, delete, export })
        {
            chats.Subcommands.Add(command);
        }

        return chats;
    }

    private static string ArchiveFilter(bool archived, bool all) => (archived, all) switch
    {
        (true, true) => throw new ServiceException("Use --archived or --all, not both."),
        (true, false) => ArchiveFilters.Only,
        (false, true) => ArchiveFilters.All,
        _ => ArchiveFilters.Exclude,
    };

    private static string Name(ConversationSummary chat) =>
        $"\"{TerminalText.Clean(chat.Title ?? chat.Preview ?? "an empty chat")}\" ({ChatListing.ShortId(chat.Id)})";

    private static async Task<int> ListChatsAsync(Installation installation, string archived, string? query, int limit)
    {
        using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
        var found = await service.ListConversationsAsync(archived, query, limit, CancellationToken.None);
        var output = OpenOutput();
        if (found.Count == 0)
        {
            await output.WriteLineAsync(query is null ? "There are no chats." : "No chat matches.");
            return 0;
        }

        foreach (var line in ChatListing.Lines(found))
        {
            await output.WriteLineAsync(line);
        }

        return 0;
    }

    private static async Task<int> ChangeChatAsync(
        Installation installation,
        string which,
        UpdateConversationRequest change,
        Func<ConversationSummary, string> report)
    {
        using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
        var id = await ChatListing.FindAsync(service, which, CancellationToken.None);
        var updated = await service.UpdateConversationAsync(id, change, CancellationToken.None);
        await OpenOutput().WriteLineAsync(report(updated));
        return 0;
    }

    private static async Task<int> DeleteChatAsync(Installation installation, string which, bool withoutAsking)
    {
        using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
        var id = await ChatListing.FindAsync(service, which, CancellationToken.None);
        var chat = (await service.GetConversationAsync(id, CancellationToken.None)).Summary;
        var output = OpenOutput();
        if (!withoutAsking)
        {
            if (Console.IsInputRedirected)
            {
                throw new ServiceException("Deleting asks first, and there is no one to ask. Add --yes to delete anyway.");
            }

            await output.WriteAsync($"Delete {Name(chat)} for good? [y/N] ");
            if (Console.ReadLine()?.Trim().ToLowerInvariant() is not ("y" or "yes"))
            {
                await output.WriteLineAsync("Not deleted.");
                return 1;
            }
        }

        await service.DeleteConversationAsync(id, CancellationToken.None);
        await output.WriteLineAsync($"Deleted {Name(chat)}.");
        return 0;
    }

    private static async Task<int> ExportChatAsync(Installation installation, string which, string? file)
    {
        // Refused before anything is fetched, so that no existing file is replaced.
        if (file is not null && File.Exists(file))
        {
            throw new ServiceException($"{file} already exists. Choose another name, or remove it first.");
        }

        using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
        var id = await ChatListing.FindAsync(service, which, CancellationToken.None);
        var markdown = await service.ExportConversationAsync(id, CancellationToken.None);
        if (file is null)
        {
            await OpenOutput().WriteAsync(markdown);
            return 0;
        }

        await File.WriteAllTextAsync(file, markdown, Utf8);
        await OpenOutput().WriteLineAsync($"Wrote {file}.");
        return 0;
    }

    private static async Task<int> ChatAsync(Installation installation, string? resume)
    {
        using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
        var earlier = resume is null ? (Guid?)null : await ResumedChatAsync(service, resume);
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
            new ChatSession(service, Environment.CurrentDirectory, read, answer, screen, earlier).RunAsync(CancellationToken.None);
    }

    // No id means the chat that was last active.
    private static async Task<Guid> ResumedChatAsync(ServiceClient service, string which)
    {
        if (which.Length > 0)
        {
            return await ChatListing.FindAsync(service, which, CancellationToken.None);
        }

        var latest = await service.ListConversationsAsync(ArchiveFilters.Exclude, query: null, limit: 1, CancellationToken.None);
        return latest.Count == 1 ? latest[0].Id : throw new ServiceException("There is no earlier chat to carry on with.");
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
