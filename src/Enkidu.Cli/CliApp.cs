using System.CommandLine;
using System.CommandLine.Invocation;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Enkidu.Cli.Live;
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
            var (remote, program) = (RemoteOption(), RemoteProgramOption());
            installation = WithRemote(installation, remote, program, args);
            return await Commands(installation, serve, remote, program).Parse(args).InvokeAsync(new InvocationConfiguration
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

    // The options are read before the commands are built, since what they name is what every command speaks to.
    private static Installation WithRemote(Installation installation, Option<string?> remote, Option<string?> program, string[] args)
    {
        var chosen = new RootCommand { remote, program };
        chosen.TreatUnmatchedTokensAsErrors = false;
        var found = chosen.Parse(args);
        // Left to the parse of the whole command line, which says what is wrong with them.
        if (found.Errors.Count > 0)
        {
            return installation;
        }

        return found.GetValue(remote)?.Trim() is { Length: > 0 } destination
            ? installation with { Remote = new RemoteTarget(destination, found.GetValue(program)?.Trim() is { Length: > 0 } name ? name : "enkidu") }
            : installation;
    }

    private static Option<string?> RemoteOption() => new("--remote")
    {
        Description = "Use the service on another computer, reached over ssh: a host, user@host, or a name from your ssh config. "
            + "Else the ENKIDU_REMOTE variable names it, and --remote \"\" brings it back to this computer.",
        DefaultValueFactory = _ => Environment.GetEnvironmentVariable("ENKIDU_REMOTE"),
        Recursive = true,
    };

    private static Option<string?> RemoteProgramOption() => new("--remote-program")
    {
        Description = "How to run enkidu on that computer when it is not on the path there: its full path. Else ENKIDU_REMOTE_PROGRAM names it.",
        DefaultValueFactory = _ => Environment.GetEnvironmentVariable("ENKIDU_REMOTE_PROGRAM"),
        Recursive = true,
    };

    // For the commands that set up or run on this computer, which have no meaning for another one.
    internal static void RefuseRemote(Installation installation, string command)
    {
        if (installation.Remote is { } remote)
        {
            throw new ServiceException($"`enkidu {command}` works on this computer only. Run it on {remote.Destination}, or leave out --remote.");
        }
    }

    private static RootCommand Commands(Installation installation, Func<Task<int>> serve, Option<string?> remote, Option<string?> remoteProgram)
    {
        var chatResume = ResumeOption();
        var rootResume = ResumeOption();
        var (chatModel, chatReasoning, chatAgent, chatSpace) = (ModelOption(), ReasoningOption(), AgentOption(), SpaceOption());
        var (rootModel, rootReasoning, rootAgent, rootSpace) = (ModelOption(), ReasoningOption(), AgentOption(), SpaceOption());
        // What the menu runs in place of a chat; set once the commands are built.
        RootCommand? built = null;
        Task<int> Chat(
            ParseResult result, Option<string?> resume, Option<string?> model, Option<string?> reasoning, Option<string?> agent, Option<string?> space,
            bool menuFirst = false) =>
            ChatAsync(
                installation,
                result.GetResult(resume) is null ? null : result.GetValue(resume) ?? "",
                result.GetValue(model),
                result.GetValue(reasoning),
                result.GetValue(agent),
                result.GetValue(space),
                // Without a word to say what it is for, enkidu asks at a terminal.
                menuFirst && new Option[] { resume, model, reasoning, agent, space }.All(option => result.GetResult(option) is null) ? arguments => built!.Parse(arguments).InvokeAsync() : null);

        var chat = new Command("chat", "Chat in a new conversation, or carry on with an earlier one. Without options, enkidu by itself opens a menu at a terminal first.")
        {
            chatResume,
            chatModel,
            chatReasoning,
            chatAgent,
            chatSpace,
        };
        chat.SetAction((result, _) => Chat(result, chatResume, chatModel, chatReasoning, chatAgent, chatSpace));
        var background = new Command("serve", "Run the service in the foreground.");
        background.SetAction((_, _) =>
        {
            RefuseRemote(installation, "serve");
            return serve();
        });
        var stop = new Command("stop", "Stop the running service.");
        stop.SetAction((_, _) => StopAsync(installation));
        var status = new Command("status", "Show the running service, starting it if needed, and whether it confines what it runs.");
        status.SetAction(async (_, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var output = OpenOutput();
            var found = await service.FindStatusAsync(CancellationToken.None)
                ?? throw new ServiceException("The service stopped answering.");
            foreach (var line in StatusListing.Lines(found).Select(TerminalText.Clean))
            {
                await output.WriteLineAsync(line);
            }

            return 0;
        });

        var root = new RootCommand("A personal agent you run yourself.")
        {
            remote, remoteProgram, RemoteCommand.Create(installation), BackupCommands.Backup(installation, () => DateTime.Now, OpenOutput), BackupCommands.Restore(installation, OpenOutput, Terminal()),
            MoveCommands.Create(installation, () => DateTime.Now, OpenOutput, () => StopAsync(installation), () => TurnStartupOff(installation)),
            TimeZoneCommands.Create(installation, OpenOutput),
            WebCommands.Create(installation, OpenOutput, () => RestartAsync(installation)), BrowserCommands.Create(installation, OpenOutput),
            chat, Chats(installation), Models(installation), Providers(installation), VaultCommands.Create(installation, OpenOutput, Terminal()), TelegramCommands.Create(installation, OpenOutput, Terminal()), Agents(installation), Spaces(installation), Tasks(installation), Approvals(installation), AnswerCommand.Create(installation), Tools(installation), Knowledge(installation), ChangeCommands.Changes(installation, OpenOutput), ChangeCommands.Undo(installation, OpenOutput), SuggestionCommands.Create(installation, OpenOutput), Files(installation), Mcp(installation), ExtensionCommands.Create(installation, OpenOutput), Usage(installation), background, status, StartAtLogin(installation), stop,
            DoctorCommands.Create(installation, OpenOutput, Terminal(), () => StartupFindings(installation)),
            rootResume, rootModel, rootReasoning, rootAgent, rootSpace,
        };
        root.SetAction((result, _) => Chat(result, rootResume, rootModel, rootReasoning, rootAgent, rootSpace, menuFirst: true));
        built = root;
        root.Options.OfType<VersionOption>().Single().Action = new ShowVersion();
        return root;
    }

    private static Option<string?> ResumeOption() => new("--resume")
    {
        Description = "Carry on with an earlier chat: the id from \"enkidu chats list\", or the latest chat when none is given.",
        Arity = ArgumentArity.ZeroOrOne,
    };

    private static Option<string?> AgentOption() => new("--agent")
    {
        Description = "Start a new chat with this agent: a name from \"enkidu agents\". A chat keeps its agent, so it cannot be combined with --resume.",
    };

    private static Option<string?> SpaceOption() => new("--space")
    {
        Description = "Start a new chat in this space: a name from \"enkidu spaces\". A chat stays in its space, so it cannot be combined with --resume.",
    };

    private static Command Spaces(Installation installation)
    {
        var spaces = new Command("spaces", "List the spaces a chat can be had in, or create and change them.");
        spaces.SetAction(async (_, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var output = OpenOutput();
            foreach (var line in SpaceListing.Lines(await service.ListSpacesAsync(CancellationToken.None)))
            {
                await output.WriteLineAsync(line);
            }

            return 0;
        });
        TeamCommands.Add(spaces, installation, agents: false, OpenOutput);
        return spaces;
    }

    private static Command Tools(Installation installation)
    {
        var tools = new Command("tools", "List the custom tools you wrote, and whether each is trusted.");
        tools.SetAction(async (_, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var output = OpenOutput();
            foreach (var line in ToolListing.Lines(await service.ListToolsAsync(CancellationToken.None)))
            {
                await output.WriteLineAsync(line);
            }

            return 0;
        });
        return tools;
    }

    private static Command Knowledge(Installation installation)
    {
        var knowledge = new Command("knowledge", "List the knowledge documents agents can read, or show one.");
        var space = KnowledgeCommands.SpaceOption();
        knowledge.Options.Add(space);
        knowledge.SetAction(async (result, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var spaceId = await KnowledgeCommands.SpaceIdAsync(service, result.GetValue(space));
            var output = OpenOutput();
            foreach (var line in KnowledgeListing.Lines(await service.ListKnowledgeAsync(CancellationToken.None, spaceId)))
            {
                await output.WriteLineAsync(line);
            }

            return 0;
        });
        KnowledgeCommands.Add(knowledge, installation, OpenOutput);
        return knowledge;
    }

    private static Command Files(Installation installation)
    {
        var files = new Command("files", "List the files agents made and the ones in the files folders, or show, open, rename, describe or remove one.");
        var space = FileCommands.SpaceOption();
        var task = FileCommands.TaskOption();
        var state = FileCommands.StateOption();
        files.Options.Add(space);
        files.Options.Add(task);
        files.Options.Add(state);
        files.SetAction(async (result, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var query = await FileCommands.QueryAsync(service, result.GetValue(space), result.GetValue(task), result.GetValue(state));
            var output = OpenOutput();
            foreach (var line in FileListing.Lines(await service.ListFilesAsync(CancellationToken.None, query), service.Zone))
            {
                await output.WriteLineAsync(line);
            }

            return 0;
        });
        FileCommands.Add(files, installation, OpenOutput, FileOpener.Open);
        return files;
    }

    private static Command Providers(Installation installation)
    {
        var providers = new Command("providers", "List the providers that are used with a key, and whether each key is set, or set and remove them.");
        providers.SetAction(async (_, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var output = OpenOutput();
            foreach (var line in ProviderListing.Lines(await service.ListProvidersAsync(CancellationToken.None)).Select(TerminalText.Clean))
            {
                await output.WriteLineAsync(line);
            }

            return 0;
        });
        ProviderCommands.Add(providers, installation, OpenOutput, Terminal());
        return providers;
    }

    private static ProviderTerminal Terminal() => new(
        ProviderCommands.ReadPiped(Console.OpenStandardInput()),
        Console.IsInputRedirected ? null : () => Console.ReadKey(intercept: true),
        Console.ReadLine);

    private static Command Mcp(Installation installation)
    {
        var mcp = new Command("mcp", "List the MCP servers you connected, and whether each is running.");
        mcp.SetAction(async (_, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var output = OpenOutput();
            foreach (var line in McpListing.Lines(await service.ListMcpServersAsync(CancellationToken.None)))
            {
                await output.WriteLineAsync(line);
            }

            return 0;
        });
        return mcp;
    }

    private static Command Agents(Installation installation)
    {
        var agents = new Command("agents", "List the agents a chat can be had with, or create and change them.");
        agents.SetAction(async (_, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var output = OpenOutput();
            foreach (var line in AgentListing.Lines(await service.ListAgentsAsync(CancellationToken.None)))
            {
                await output.WriteLineAsync(line);
            }

            return 0;
        });
        TeamCommands.Add(agents, installation, agents: true, OpenOutput);
        return agents;
    }

    private static Command Tasks(Installation installation)
    {
        var tasks = new Command("tasks", "List the tasks, whether each is held or released, and when each would next run, or add, change, release and run them.");
        tasks.SetAction(async (_, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var output = OpenOutput();
            foreach (var line in TaskListing.Lines(await service.ListTasksAsync(CancellationToken.None), service.Zone))
            {
                await output.WriteLineAsync(line);
            }

            return 0;
        });
        TaskCommands.Add(tasks, installation, OpenOutput);
        return tasks;
    }

    private static Command StartAtLogin(Installation installation)
    {
        var action = new Argument<string>("action") { Description = "on to start the service when you log in, off to stop doing so, or status." };
        action.AcceptOnlyFromAmong("on", "off", "status");
        var startup = new Command(
            "startup", "Start the service when you log in: through the Run key on Windows, or a systemd user unit on Linux. Off unless you turn it on.") { action };
        startup.SetAction((result, _) =>
        {
            RefuseRemote(installation, "startup");
            if (result.GetValue(action) == "on" && installation.Moving?.Refusal() is { } moved)
            {
                throw new ServiceException(moved);
            }

            var (exitCode, message) = (0, "");
            if (OperatingSystem.IsWindows())
            {
                var command = Startup.Command(Environment.ProcessPath!, Environment.GetCommandLineArgs());
                (exitCode, message) = Startup.Apply(
                    result.GetValue(action)!, new StartupEntry(StartupEntry.RunKey, StartupEntry.ValueName), command);
            }
            else if (OperatingSystem.IsLinux())
            {
                var unit = LinuxStartup.UnitText(
                    Startup.Program(Environment.ProcessPath!, Environment.GetCommandLineArgs()), installation.ServiceEnvironment);
                (exitCode, message) = LinuxStartup.Apply(
                    result.GetValue(action)!,
                    LinuxStartup.UnitPath(Environment.GetEnvironmentVariable),
                    unit,
                    Environment.UserName,
                    installation.ReadEndpoint().ProcessId is not null,
                    LinuxStartup.RunProgram);
            }
            else
            {
                (exitCode, message) = (1, Startup.Unsupported);
            }

            (exitCode == 0 ? Console.Out : Console.Error).WriteLine(exitCode == 0 ? message : $"enkidu: {message}");
            return Task.FromResult(exitCode);
        });
        return startup;
    }

    // The unit file is what starts Enkidu on a server, and what this program writes there is known here.
    private static IEnumerable<DoctorFinding> StartupFindings(Installation installation) => OperatingSystem.IsLinux()
        ? DoctorCommands.UnitFindings(
            LinuxStartup.UnitPath(Environment.GetEnvironmentVariable),
            LinuxStartup.UnitText(Startup.Program(Environment.ProcessPath!, Environment.GetCommandLineArgs()), installation.ServiceEnvironment))
        : [];

    // Only the entry that starts this install: another one serves another home folder, and is left alone.
    private static string? TurnStartupOff(Installation installation)
    {
        if (OperatingSystem.IsWindows())
        {
            var command = Startup.Command(Environment.ProcessPath!, Environment.GetCommandLineArgs());
            var entry = new StartupEntry(StartupEntry.RunKey, StartupEntry.ValueName);
            return entry.Read() == command ? Startup.Apply("off", entry, command).Message : null;
        }

        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        var unit = LinuxStartup.UnitText(
            Startup.Program(Environment.ProcessPath!, Environment.GetCommandLineArgs()), installation.ServiceEnvironment);
        var path = LinuxStartup.UnitPath(Environment.GetEnvironmentVariable);
        return File.Exists(path) && File.ReadAllText(path) == unit
            ? LinuxStartup.Apply("off", path, unit, Environment.UserName, serviceRunning: false, LinuxStartup.RunProgram).Message
            : null;
    }

    private static Command Approvals(Installation installation)
    {
        var approvals = new Command("approvals", "List what is waiting for an answer: calls that need approval, which you answer by carrying on with their chat, and questions from task runs, which \"enkidu answer\" answers.");
        approvals.SetAction(async (_, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var output = OpenOutput();
            foreach (var line in TaskListing.ApprovalLines(await service.ListPendingApprovalsAsync(CancellationToken.None), service.Zone))
            {
                await output.WriteLineAsync(line);
            }

            return 0;
        });
        return approvals;
    }

    private static Command Usage(Installation installation)
    {
        var by = new Option<string>("--by") { Description = "What to add the calls up by.", DefaultValueFactory = _ => UsageDimensions.Day };
        by.AcceptOnlyFromAmong([.. UsageDimensions.All]);
        var since = new Option<string?>("--since")
        {
            Description = "The first day to count: 7d for the last seven days, today included, or a day written yyyy-MM-dd. Without it, the last 30 days.",
        };
        since.Validators.Add(result =>
        {
            if (result.GetValue(since) is { } text && UsageListing.Since(text, Today()) is null)
            {
                result.AddError("--since must be a number of days such as 7d, or a day written yyyy-MM-dd.");
            }
        });
        var usage = new Command("usage", "Show what the model calls cost: replies, titles, summaries and searches, added up.") { by, since };
        usage.SetAction(async (result, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var from = result.GetValue(since) is { } text ? UsageListing.Since(text, Today(service.Zone)) : null;
            var report = await service.GetUsageAsync(result.GetValue(by)!, from, CancellationToken.None);
            var output = OpenOutput();
            foreach (var line in UsageListing.Lines(report))
            {
                await output.WriteLineAsync(line);
            }

            return 0;
        });
        return usage;
    }

    private static DateOnly Today(TimeZoneInfo? zone = null) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone ?? TimeZoneInfo.Local).DateTime);

    private static Option<string?> ModelOption() => new("--model")
    {
        Description = "Use this model in the chat: an id from \"enkidu models\".",
    };

    private static Option<string?> ReasoningOption()
    {
        var option = new Option<string?>("--reasoning")
        {
            Description = $"How much the model reasons: {string.Join(", ", ModelListing.LevelWords)}. A level the model allows.",
        };
        option.AcceptOnlyFromAmong([.. ModelListing.LevelWords]);
        return option;
    }

    private static Command Models(Installation installation)
    {
        var words = new Argument<string[]>("words") { Description = "Words to look for in the id and name.", Arity = ArgumentArity.ZeroOrMore };
        var limit = new Option<int>("--limit") { Description = "The most models to show.", DefaultValueFactory = _ => 50 };
        limit.Validators.Add(result =>
        {
            if (result.GetValue(limit) is < 1 or > 1000)
            {
                result.AddError("--limit must be from 1 to 1000.");
            }
        });
        var models = new Command("models", "List the models a chat can use, with context length, prices per million tokens and reasoning levels.")
        {
            words,
            limit,
        };
        models.SetAction((result, _) => ListModelsAsync(installation, string.Join(' ', result.GetValue(words)!), result.GetValue(limit)));
        return models;
    }

    private static async Task<int> ListModelsAsync(Installation installation, string words, int limit)
    {
        using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
        var found = await service.ListModelsAsync(words.Length == 0 ? null : words, limit, CancellationToken.None);
        var output = OpenOutput();
        if (found.Items.Count == 0)
        {
            await output.WriteLineAsync("No model matches.");
            return 0;
        }

        foreach (var line in ModelListing.Lines(found.Items, found.DefaultModel))
        {
            await output.WriteLineAsync(line);
        }

        return 0;
    }

    private static Command Chats(Installation installation)
    {
        var chats = new Command("chats", "List, search, rename, archive, delete and export earlier chats. Alone, it lists them.");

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
        Task<int> List(ParseResult result, CancellationToken cancellationToken) => ListChatsAsync(
            installation, ArchiveFilter(result.GetValue(archived), result.GetValue(all)), query: null, result.GetValue(limit));
        var list = new Command("list", "List chats, most recently active first.") { archived, all, limit };
        list.SetAction(List);
        chats.Options.Add(archived);
        chats.Options.Add(all);
        chats.Options.Add(limit);
        chats.SetAction(List);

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

        foreach (var line in ChatListing.Lines(found, service.Zone))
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

    private static async Task<int> ChatAsync(
        Installation installation, string? resume, string? model, string? reasoning, string? agentName, string? spaceName,
        Func<string[], Task<int>>? menu = null)
    {
        if (resume is not null && agentName is not null)
        {
            throw new ServiceException("A chat keeps its agent for good, so --agent starts a new chat. Use it without --resume.");
        }

        if (resume is not null && spaceName is not null)
        {
            throw new ServiceException("A chat stays in its space for good, so --space starts a new chat. Use it without --resume.");
        }

        using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
        var space = spaceName is null ? null : await SpaceListing.FindAsync(service, spaceName, CancellationToken.None);
        var agent = agentName is null ? null : await AgentListing.FindAsync(service, agentName, CancellationToken.None, space?.Id);
        await BringSpaceAsync();
        var earlier = resume is null ? (Guid?)null : await ResumedChatAsync(service, resume);
        // Said before the chat starts, so that a model that does not exist stops it there.
        var choice = model is null && reasoning is null
            ? null
            : new ChatChoice(
                model is null ? null : (await ModelListing.FindAsync(service, model, CancellationToken.None)).Id,
                reasoning is null ? null : ModelListing.ForService(reasoning));
        var input = OpenInput();
        var output = OpenOutput();
        // The live screen needs a terminal on both sides; otherwise lines are read and written as they come.
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            // Set up after the output, whose encoding it takes over.
            var screen = new ChatScreen(output, Console.IsOutputRedirected ? null : AnsiConsole.Console);
            await ChatSessionAsync(screen, ChatInput.Lines(input, screen), ChatInput.Answers(input, screen), choose: null);
            return 0;
        }

        // A command picked from the menu is run with the screen given back, since it writes on the terminal as any command
        // does, and then the menu comes again.
        await StartMenu.LoopAsync(
            async first =>
            {
                using var terminal = new SystemTerminal(output);
                var palette = Palette.FromEnvironment();
                // Asked before the keys are read, since the answers arrive as keys.
                var graphics = palette.Colored ? TerminalGraphics.Detect(terminal, TimeSpan.FromMilliseconds(300)) : null;
                await using var live = new LiveScreen(terminal, palette);
                live.Start();
                var chat = new ChatScreen(live, graphics);
                if (menu is not null)
                {
                    if (first)
                    {
                        chat.Welcome(ChatSession.Version(), Environment.CurrentDirectory);
                    }

                    switch (await StartMenu.RunAsync(service, live.ChooseAsync, CancellationToken.None))
                    {
                        case StartChoice.Quit:
                            return null;
                        case StartChoice.Run run:
                            return run.Arguments;
                        case StartChoice.Resume resumed:
                            earlier = resumed.Id;
                            break;
                        case StartChoice.NewChat fresh:
                            space = fresh.Space;
                            agent = fresh.Agent;
                            break;
                    }
                }

                await BringSpaceAsync();
                await ChatSessionAsync(chat, live.ReadAsync, live.AnswerAsync, live.ChooseAsync);
                return null;
            },
            async command =>
            {
                try
                {
                    await menu!(command);
                }
                // The same problems that end a command run by itself, said the same way; here the menu goes on.
                catch (Exception exception) when (exception is ServiceException or HttpRequestException or IOException
                    or InvalidDataException or UnauthorizedAccessException or Win32Exception)
                {
                    Console.Error.WriteLine($"enkidu: {exception.Message}");
                }
            },
            () =>
            {
                Console.WriteLine();
                Console.WriteLine("Press any key to go back to the menu.");
                Console.ReadKey(intercept: true);
            });
        return 0;

        // An agent of a space, named from outside it, brings its space.
        async Task BringSpaceAsync()
        {
            if (space is null && agent?.Space is { } home)
            {
                space = await SpaceListing.FindAsync(service, home, CancellationToken.None);
            }
        }

        Task ChatSessionAsync(ChatScreen screen, ReadEntry read, ReadAnswer answer, ChooseEntry? choose) =>
            new ChatSession(service, Environment.CurrentDirectory, read, answer, screen, earlier, choice, choose, agent, space, installation.Remote is not null)
                .RunAsync(CancellationToken.None);
    }

    // No id means the chat that was last active.
    private static Task<Guid> ResumedChatAsync(ServiceClient service, string which) => which.Length > 0
        ? ChatListing.FindAsync(service, which, CancellationToken.None)
        : ChatListing.LatestAsync(service, CancellationToken.None);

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

    // Stops the running service and starts it again, so that a setting it reads at its start applies.
    private static async Task RestartAsync(Installation installation)
    {
        await StopAsync(installation);
        using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
    }

    private static async Task<int> StopAsync(Installation installation)
    {
        if (installation.Remote is { } remote)
        {
            return await StopRemoteAsync(remote);
        }

        var endpoint = installation.ReadEndpoint();
        using var service = new ServiceClient(endpoint);
        if (await service.FindStatusAsync(CancellationToken.None) is not { } status)
        {
            Console.WriteLine("The enkidu service is not running.");
            return 0;
        }

        BackgroundService.CheckHome(status, installation.Home, endpoint.Address);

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

    private static async Task<int> StopRemoteAsync(RemoteTarget remote)
    {
        Console.WriteLine(await RemoteConnection.StopAsync(remote, Console.Error, CancellationToken.None)
            ? $"The enkidu service on {remote.Destination} has stopped."
            : $"The enkidu service on {remote.Destination} is not running.");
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
