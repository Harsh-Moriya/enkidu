using System.Net;
using Enkidu.Cli;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Accounts;
using Enkidu.Core.Backup;
using Enkidu.Core.Changes;
using Enkidu.Core.Conversations;
using Enkidu.Core.CustomTools;
using Enkidu.Core.Diagnosis;
using Enkidu.Core.Extensions;
using Enkidu.Core.Files;
using Enkidu.Core.Knowledge;
using Enkidu.Core.Learning;
using Enkidu.Core.Mcp;
using Enkidu.Core.Models;
using Enkidu.Core.Removal;
using Enkidu.Core.Storage;
using Enkidu.Core.Tasks;
using Enkidu.Core.Telegram;
using Enkidu.Core.Team;
using Enkidu.Core.Tools;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Compact;

namespace Enkidu.Service;

/// <summary>A running service. It holds its home folder's lock until it is disposed.</summary>
public sealed class EnkiduService : IAsyncDisposable
{
    private const int LogFilesKept = 14;

    /// <summary>Sends OpenRouter's requests somewhere else, such as to a proxy.</summary>
    public static string OpenRouterAddressVariable => ProviderTable.OpenRouter.AddressVariable;

    /// <summary>Sends the Telegram bot's requests somewhere else, such as to a stand-in for Telegram.</summary>
    public const string TelegramAddressVariable = "ENKIDU_TELEGRAM_ADDRESS";

    /// <summary>The environment variable that names an address to stand in for all of Google's, for tests.</summary>
    public const string GoogleAddressVariable = "ENKIDU_GOOGLE_ADDRESS";

    /// <summary>The environment variable that names an address to stand in for all of Microsoft's, for tests.</summary>
    public const string MicrosoftAddressVariable = "ENKIDU_MICROSOFT_ADDRESS";

    // One for the whole process; connections are renewed now and then so that address changes are noticed.
    private static readonly HttpClient ProviderHttp =
        new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10) }) { Timeout = Timeout.InfiniteTimeSpan };

    private readonly EnkiduPaths _paths;
    private readonly WebApplication _app;
    private readonly Database _database;
    private readonly Logger _logger;
    private readonly IDisposable _instanceLock;
    private readonly TelegramBot _telegram;
    private readonly TelegramNotifier _notifier;
    private readonly PushSender? _push;
    private readonly NoticeFeed _notices;

    private EnkiduService(
        EnkiduPaths paths, WebApplication app, Database database, Logger logger, IDisposable instanceLock, TelegramBot telegram,
        TelegramNotifier notifier, PushSender? push, NoticeFeed notices)
    {
        _telegram = telegram;
        _notifier = notifier;
        _push = push;
        _notices = notices;
        _paths = paths;
        _app = app;
        _database = database;
        _logger = logger;
        _instanceLock = instanceLock;
    }

    public Uri Address => new(_app.Urls.First());

    /// <summary>Where the web app's listener is; null while the web app is off.</summary>
    internal Uri? WebAddress => _app.Urls.Count > 1 ? new(_app.Urls.Last()) : null;

    /// <summary>Every route there is, for checking what each listener refuses.</summary>
    internal IReadOnlyList<(string Method, string Route)> Routes =>
    [
        .. ((IEndpointRouteBuilder)_app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .SelectMany(endpoint => endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"],
                (endpoint, method) => (method, endpoint.RoutePattern.RawText!)),
    ];

    /// <param name="paths">The home folder and config directory to serve.</param>
    /// <param name="environment">Looks up environment variables.</param>
    /// <param name="port">Replaces the configured port; 0 picks a free one.</param>
    /// <param name="model">Answers the messages; the model providers when null.</param>
    /// <param name="cancellationToken">Abandons the start.</param>
    /// <exception cref="IOException">Another service holds the home folder, or the port is taken.</exception>
    /// <exception cref="InvalidDataException">The config file, the database or a provider's address cannot be used.</exception>
    public static async Task<EnkiduService> StartAsync(
        EnkiduPaths paths,
        Func<string, string?> environment,
        int? port = null,
        IChatModel? model = null,
        IChatModel? titleModel = null,
        ModelCatalog? catalog = null,
        CancellationToken cancellationToken = default)
    {
        // The programs the service runs would otherwise keep its requests and time limits waiting.
        ThreadFloor.Raise();

        if (MovedNote.Refusal(paths) is { } moved)
        {
            throw new IOException(moved);
        }

        // The lock comes first: only its holder may create the token, migrate the database or write the log.
        var instanceLock = ServiceLock.TryAcquire(paths)
            ?? throw new HomeInUseException($"Another enkidu service is already using {paths.Home}.");
        var logger = CreateLogger(paths);
        var database = new Database(paths.DatabaseFile);
        WebApplication? app = null;
        TelegramBot? telegram = null;
        TelegramNotifier? notifier = null;
        NoticeFeed? notices = null;
        PushSender? push = null;
        try
        {
            // What a service that died left behind must not be taken for this one.
            ServiceRecord.Delete(paths);
            HomeBootstrap.Run(paths);
            // Made so that there is a folder to keep confined chats out of before anything is in it.
            Directory.CreateDirectory(paths.ExtensionsDirectory);
            var config = EnkiduConfig.Load(paths);
            // What reads now is what a repair would put back.
            LastGood.Keep(paths);
            var time = new ZonedTime(config.TimeZone);
            var secrets = new Secrets(paths, environment);
            var token = secrets.GetOrCreateApiToken();
            var sandbox = Sandbox.Detect(
                config.Sandbox ?? new SandboxSettings(), [paths.Home, paths.ConfigDirectory], paths.IsInFiles,
                InstalledFiles.Of(Environment.ProcessPath!, paths.ExtensionsDirectory, environment));
            LogSandbox(logger, sandbox);
            database.Migrate();
            var files = new FileCatalog(
                paths, database, time, error => logger.Warning(error, "Could not bring the file catalog in step with the files folders"));
            // Files put in or taken from the folders while the service was off.
            files.Reconcile();
            var events = new EventLog(database, time);
            var images = new ImageFiles(paths.AttachmentsDirectory);
            var sent = new SentFiles(paths.SentDirectory);
            var webStore = new WebStore(database, time);
            var phone = new PhoneFiles(sent, () => config.Web is not null && webStore.AnySignedIn(), () => telegram);
            var conversations = new ConversationStore(database, events, time, images);
            // Only a service that died mid-reply leaves a turn running, and clients must not see it as alive.
            conversations.InterruptRunningTurns();
            // Task runs are built after the turns they start, which in turn ask the broker.
            TaskRuns? taskRuns = null;
            var approvals = new ApprovalBroker(
                conversations, (tool, scope, ownFiles, allowed) => Policy.RuleFor(paths, tool, scope, ownFiles, allowed), time, root => taskRuns?.WaitLimit(root),
                root => taskRuns?.Waiting(root));
            var usage = new UsageLog(database, time);
            var schemas = new ToolSchemas();
            // Known once the API is listening, and asked for only when a reply is made.
            Uri? listening = null;
            var extensions = ExtensionSet.Load(ExtensionLibrary.Find(paths), found => new ExtensionHost
            {
                Paths = paths,
                Folder = found.Folder,
                StateFolder = paths.ExtensionStateDirectory(found.Name),
                Environment = environment,
                Secrets = secrets,
                Conversations = conversations,
                Approvals = approvals,
                Usage = usage,
                Tools = schemas,
                Address = () => listening!,
            });
            foreach (var extension in extensions.Describe().Where(extension => extension.Problem is not null))
            {
                logger.Warning("The extension {Extension} is not loaded: {Reason}", extension.Name, extension.Problem);
            }

            var changes = new ChangeLog(paths, database, time);
            var addresses = ProviderTable.All.ToDictionary(provider => provider.Name, provider => AddressOf(provider, environment, logger));
            List<Tool> tools =
            [
                ReadFileTool.Create(sandbox, paths.ToolOutputDirectory, paths.ConfigDirectory, paths.SkillsDirectoryOf),
                WriteFileTool.Create(sandbox, paths, files, changes),
                EditFileTool.Create(sandbox, paths, files, changes),
                ShellTool.Create(secrets, sandbox),
                WebFetchTool.Create(),
                LoadSkillTool.Create(paths),
                AboutTool.Create(),
                MemoryTool.Create(paths, changes),
                ReadKnowledgeTool.Create(paths),
                // The bot is made below, from parts that are made from these tools.
                SendFileTool.Create(sandbox, paths, phone.SendAsync),
                NotifyUserTool.Create((message, cancellationToken) => notifier!.SendAsync(message, cancellationToken)),
            ];
            // Filled once every tool is made; an agent can be given only tools there are.
            List<string> toolNames = [];
            var knownTools = new KnownTools(paths, toolNames);
            var editor = new TeamEditor(paths, knownTools, time, changes);
            var taskStates = new TaskStore(database, time);
            // Who waits for an answer is known to a part made below, as the phone is.
            WaitingApprovals? waiting = null;
            tools.Add(CheckTool.Create(
                paths, taskStates, conversations, time, secrets, sandbox, () => telegram!.Status(), () => waiting!.List()));
            var taskEditor = new TaskEditor(paths, taskStates, time);
            var knowledgeEditor = new KnowledgeEditor(paths, time, changes);
            var suggestions = new Suggestions(database, paths, changes, editor, knowledgeEditor, time);
            tools.Add(ManageTool.Create(editor, taskEditor));
            tools.Add(KnowledgeTool.Create(knowledgeEditor));
            var chatReader = new ChatReader(database, paths, time);
            tools.Add(SuggestTool.Create(suggestions, paths, chatReader));
            tools.Add(ReadChatsTool.Create(chatReader));
            // Handed work is answered by the runner, which is made below from the tools, this one among them.
            TurnRunner turns = null!;
            var handOffs = new HandOffs(
                paths, conversations, (id, turn) => turns.RunUntilEndOfAsync(id, turn), (id, turn) => turns.CancelAsync(id, turn),
                (id, work) => taskRuns?.HandedOn(id, work) ?? work);
            tools.Add(DelegateTool.Create(paths, handOffs));
            tools.Add(SpawnTool.Create(handOffs));
            tools.Add(AskUserTool.Create(approvals));
            var liveModels = new LiveModels(paths, config);
            var liveLimits = new LiveLimits(paths, config);
            // Pictures and speech are OpenRouter's, so both are set up whether or not there is a key yet and used once there is one.
            var media = new OpenRouterMedia(
                ProviderHttp, addresses[ProviderTable.OpenRouterName], () => secrets.Find(ProviderTable.OpenRouterKeyName), paths.SecretsFile);
            Func<bool> hasOpenRouterKey = () => secrets.Find(ProviderTable.OpenRouterKeyName) is not null;
            tools.Add(CreateImageTool.Create(sandbox, paths, media.MakeAsync, () => liveModels.Image, sent, files));
            // OpenRouter serves the searches, so they can be made only when the cheap model is one of its own.
            const string searching = ProviderTable.OpenRouterName + ":";
            if (liveModels.Cheap.StartsWith(searching, StringComparison.Ordinal))
            {
                tools.Add(WebSearchTool.Create((query, most, cancellationToken) =>
                {
                    // Read for each search, so that a change of the model for small jobs applies to the next.
                    var cheap = liveModels.Cheap;
                    if (!cheap.StartsWith(searching, StringComparison.Ordinal))
                    {
                        throw new ModelException(
                            TurnErrorCodes.ProviderError, "Web search needs the model for small jobs to be one of OpenRouter's.");
                    }

                    var search = new OpenRouterSearch(
                        ProviderHttp,
                        addresses[ProviderTable.OpenRouterName],
                        () => secrets.Find(ProviderTable.OpenRouterKeyName),
                        paths.SecretsFile,
                        cheap[searching.Length..],
                        liveModels.SkipsReasoning(cheap));
                    return search.SearchAsync(query, most, cancellationToken);
                }));
            }

            var claudeProgram = () => ClaudeCli.Find(config.ClaudePath, environment, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            var providers = model is null
                ? Providers(paths, config, liveModels, secrets, addresses, claudeProgram, schemas, () => listening!)
                : null;
            // A provider can be used when its program is installed, when its key is set, or when it needs none.
            Func<string, bool> available = provider => provider == ClaudeCodeModel.ProviderName
                ? claudeProgram() is not null
                : ProviderTable.Find(provider) is { } entry && (entry.KeyName is null || secrets.Find(entry.KeyName) is not null);
            var sources = new Dictionary<string, Func<CancellationToken, Task<IReadOnlyList<CatalogEntry>>>>
            {
                [ClaudeCodeModel.ProviderName] = cancellationToken => ClaudeCatalog.FetchAsync(config.ClaudeModels ?? [], cancellationToken),
                [ProviderTable.OpenRouterName] = new OpenRouterCatalog(ProviderHttp, addresses[ProviderTable.OpenRouterName]).FetchAsync,
            };
            foreach (var provider in ProviderTable.All.Skip(1))
            {
                var key = () => provider.KeyName is { } name ? secrets.Find(name) : null;
                sources[provider.Name] = provider.AnthropicApi
                    ? new AnthropicCatalog(ProviderHttp, addresses[provider.Name], key).FetchAsync
                    : new OpenAiCompatibleCatalog(ProviderHttp, provider, addresses[provider.Name], key).FetchAsync;
            }

            // OpenRouter lists its models to anyone, and the others only to a key.
            catalog ??= new ModelCatalog(
                sources,
                available,
                time,
                // The reason alone: a provider that is not there is no fault of the program, and its stack says nothing more.
                (provider, error) => logger.Warning(
                    "Could not fetch the {Provider} models: {Reason}", provider,
                    error is OperationCanceledException ? "it did not answer in time." : error.Message),
                provider => provider is ClaudeCodeModel.ProviderName or ProviderTable.OpenRouterName || available(provider));
            var sideModel = new SideModel(() => liveModels.Cheap, model => ModelRouter.TrySplit(model, out var provider, out _) && available(provider));
            var library = new ConversationLibrary(database, paths.ToolOutputDirectory, time, images, sent);
            // Titles are made by the real providers, or by the model a test names, and not by a model that stands in for them.
            var namer = titleModel ?? providers;
            var titles = namer is null
                ? null
                : new ConversationTitles(
                    library,
                    namer,
                    sideModel,
                    (conversationId, error) => logger.Warning(
                        error, "Could not title conversation {ConversationId}", conversationId),
                    usage);
            var compactor = new ContextCompactor(
                conversations,
                namer ?? model ?? providers!,
                catalog,
                sideModel,
                (conversationId, error) => logger.Warning(error, "Could not summarize conversation {ConversationId}", conversationId),
                usage);
            var dictation = new Dictation(
                media,
                namer ?? model ?? providers!,
                sideModel,
                liveModels,
                usage,
                // Only the failure is logged, never what was said.
                error => logger.Warning("Could not tidy what was said: {Failure}", error.GetType().Name));
            var registry = new ToolRegistry(tools, secrets, paths.ToolOutputDirectory);
            toolNames.AddRange(registry.Definitions.Select(definition => definition.Name));
            // Made for each turn, but an agent can be given it by name, and no custom tool can take the name.
            toolNames.Add(SignInTool.Name);
            Func<QueuedTurn, TurnScope> scopeFor = turn => TurnScope.Of(paths, turn);
            var trusted = new TrustedTools(database, time);
            // A sign-in is held under a server's address, or under the name of an account.
            var accounts = new AccountStore(
                paths, key => notices?.SignInEnded(
                    key == Google.Key ? "Google" : key == MicrosoftAccount.Key ? "Microsoft" : new Uri(key).Host));
            var google = new Google(accounts, time, StandInOf(environment, GoogleAddressVariable, "Google", logger));
            var microsoft = new MicrosoftAccount(accounts, time, StandInOf(environment, MicrosoftAddressVariable, "Microsoft", logger));
            var mcp = new McpServers(secrets, sandbox, run => LogRun(logger, run), conversations.ChatOf, time, accounts, google, microsoft);
            var agent = new AgentLoop(
                conversations,
                model ?? providers!,
                registry,
                approvals,
                (folder, scope, answering) => SystemPrompt.Build(
                    paths, time, folder, scope.Agent, scope.Space, HandOffTargets.Of(paths, scope), scope.SubAgent,
                    UseServerTool.Visible(paths, scope), sandbox.Describe(SandboxRule.For(sandbox.Settings, scope)), scope.Interactive,
                    scope.Review, answering, config.Web?.Url),
                compactor,
                // A model the catalog does not know is given the images, as it may take them.
                async (id, cancellationToken) => await catalog.FindAsync(id, cancellationToken) is not (ModelLookup.Found, { AcceptsImages: false }),
                scopeFor,
                usage,
                scope => !HandOffTargets.Of(paths, scope).IsEmpty,
                // The user's tools are read afresh for each turn, so that an edit applies to the next message.
                scope =>
                {
                    List<Tool> own = [.. CustomToolLibrary.Scan(paths, scope.Space?.Name, toolNames).Tools.Select(tool => CustomTool.Create(tool, secrets, trusted, sandbox, run => LogRun(logger, run)))];
                    // The servers are named in the prompt, and their tools come when the model asks for a server.
                    if (UseServerTool.Create(UseServerTool.Visible(paths, scope), mcp) is { } useServer)
                    {
                        own.Add(useServer);
                    }

                    if (SignInTool.Create(new Vault(paths), UseServerTool.Visible(paths, scope), mcp) is { } signIn)
                    {
                        own.Add(signIn);
                    }

                    return own;
                },
                scope => SandboxRule.For(sandbox.Settings, scope),
                (conversationId, modelId) => taskRuns?.SpendStop(conversationId, modelId),
                conversationId => taskRuns?.InRun(conversationId) == true,
                conversationId => taskRuns?.InReview(conversationId) == true,
                () => phone.Reachable,
                hasOpenRouterKey,
                () => notifier?.CanNotify == true);
            turns = new TurnRunner(
                conversations,
                agent,
                () => liveModels.Default,
                report => LogTurn(logger, report),
                conversationId =>
                {
                    titles?.Request(conversationId);
                    // Files made by a command or another tool are found by looking at the chat's folder.
                    files.ReconcileChat(conversationId);
                },
                scopeFor);
            var claudeJob = new ClaudeCodeJob(
                () => claudeProgram() ?? throw ClaudeCli.NotInstalled(config.ClaudePath),
                Path.Combine(paths.StateDirectory, "claude"),
                schemas,
                () => listening!,
                conversations,
                approvals,
                usage,
                secrets,
                paths.ConfigDirectory);
            taskRuns = new TaskRuns(
                paths,
                taskStates,
                conversations,
                turns,
                usage,
                () => liveLimits.DailyCapUsd,
                time,
                (runId, error) => logger.Error(error, "Task run {RunId} could not be carried out", runId),
                claudeJob,
                ProviderTable.KnowsPrice,
                files,
                ended: runId =>
                {
                    notices?.RunEnded(runId);
                    // A run's sign-ins end with it.
                    if (taskStates.Run(runId)?.Run.ConversationId is { } chat)
                    {
                        _ = mcp.EndChatAsync(chat);
                    }
                });
            var taskSchedule = new TaskSchedule(
                paths, taskStates, taskRuns, time, (taskId, error) => logger.Error(error, "Task {TaskId} could not be scheduled", taskId));
            // A service that died left runs going; they ended with it.
            taskRuns.InterruptLeftRuns();
            claudeJob.RemoveLeftFiles();
            taskEditor.Released = taskRuns.StartReleased;
            waiting = new WaitingApprovals(conversations, approvals, taskRuns, events);
            notices = new NoticeFeed(
                conversations, events, waiting, taskRuns, time, error => logger.Warning(error, "A notice could not be made"));
            var telegramAddress = TelegramAddressOf(environment);
            var telegramStore = new TelegramStore(database, time);
            telegram = new TelegramBot(
                new TelegramApi(ProviderHttp, telegramAddress, () => secrets.Find(Secrets.TelegramTokenName)),
                telegramStore,
                taskStates,
                secrets,
                () => listening!,
                time,
                logger,
                TimeSpan.FromSeconds(2),
                () => notifier?.SendsReports == true);
            notifier = new TelegramNotifier(
                new TelegramApi(ProviderHttp, telegramAddress, () => secrets.Find(Secrets.TelegramNotifyTokenName)),
                telegramStore,
                telegram,
                secrets,
                notices,
                library,
                waiting,
                taskRuns,
                taskStates,
                config.Web?.Url,
                time,
                logger,
                TimeSpan.FromSeconds(2));
            var web = new WebParts(config.Web, webStore, new PairingCodes(time), new Confirmations(time));
            app = BuildApp(
                logger,
                () => token = secrets.CurrentApiToken(token),
                port ?? config.ServicePort,
                conversations,
                library,
                titles,
                events,
                turns,
                approvals,
                catalog,
                liveModels,
                config,
                liveLimits,
                paths,
                compactor,
                images,
                schemas,
                knownTools,
                toolNames,
                trusted,
                editor,
                knowledgeEditor,
                changes,
                suggestions,
                files, sent,
                usage,
                mcp,
                accounts,
                google,
                microsoft,
                secrets,
                sandbox,
                taskStates,
                taskEditor,
                taskRuns,
                taskSchedule,
                waiting,
                notices,
                database,
                time,
                extensions,
                telegram,
                notifier,
                token => new TelegramApi(ProviderHttp, telegramAddress, () => token),
                web,
                media,
                hasOpenRouterKey,
                dictation);
            await app.StartAsync(cancellationToken);
            listening = new Uri(app.Urls.First());
            // Queued turns run only once the service is sure to stay up.
            foreach (var conversationId in conversations.ConversationsWithQueuedTurns())
            {
                turns.Wake(conversationId);
            }

            // Listening before anything can end or ask.
            if (web.Settings is not null)
            {
                push = new PushSender(
                    web, secrets.GetOrCreatePushKeys(), notices, events, waiting, library, taskRuns, taskStates, time, logger, ProviderHttp);
                push.Start();
            }

            taskSchedule.Start();
            telegram.Start();
            notifier.Start();
            var service = new EnkiduService(paths, app, database, logger, instanceLock, telegram, notifier, push, notices);
            new ServiceRecord(service.Address, Environment.ProcessId).Save(paths);
            logger.Information(
                "Service {Version} listening on {Address}, process {ProcessId}",
                ProductVersion.Current,
                service.Address,
                Environment.ProcessId);
            return service;
        }
        catch (Exception exception)
        {
            logger.Fatal(exception, "The service failed to start");
            if (notifier is not null)
            {
                await notifier.DisposeAsync();
            }

            if (telegram is not null)
            {
                await telegram.DisposeAsync();
            }

            if (push is not null)
            {
                await push.DisposeAsync();
            }

            if (notices is not null)
            {
                await notices.DisposeAsync();
            }

            await ReleaseAsync(paths, app, database, logger, instanceLock);
            throw;
        }
    }

    /// <summary>Completes once a stop request or a termination signal has shut the API down.</summary>
    public Task WaitForShutdownAsync() => _app.WaitForShutdownAsync();

    public async ValueTask DisposeAsync()
    {
        // The bots are clients of the API, so they stop before it does; the sending one sends files through the other.
        await _notifier.DisposeAsync();
        await _telegram.DisposeAsync();
        if (_push is not null)
        {
            await _push.DisposeAsync();
        }

        // Stopping ends the running turns, which write to the database, before anything is released.
        await _app.StopAsync();
        await _notices.DisposeAsync();
        _logger.Information("Service stopped");
        await ReleaseAsync(_paths, _app, _database, _logger, _instanceLock);
    }

    private static async ValueTask ReleaseAsync(
        EnkiduPaths paths, WebApplication? app, Database database, Logger logger, IDisposable instanceLock)
    {
        if (app is not null)
        {
            await app.DisposeAsync();
        }

        ServiceRecord.Delete(paths);
        database.Dispose();
        logger.Dispose();
        // Last, so the next service starts only once the database and log are closed.
        instanceLock.Dispose();
    }

    private static Uri AddressOf(ProviderEntry provider, Func<string, string?> environment, Logger logger)
    {
        var address = provider.Address;
        if (environment(provider.AddressVariable) is { Length: > 0 } replaced)
        {
            if (!Uri.TryCreate(replaced, UriKind.Absolute, out address) || address.Scheme is not ("http" or "https"))
            {
                throw new InvalidDataException($"{provider.AddressVariable} must be an http or https address.");
            }

            // The key goes wherever this points, so the log says where that is.
            logger.Information("{Provider} requests go to {Server}", provider.Display, address.GetLeftPart(UriPartial.Authority));
        }

        return address;
    }

    // The tokens go wherever this points, so the log says where that is.
    private static string? StandInOf(Func<string, string?> environment, string variable, string service, Logger logger)
    {
        if (environment(variable) is not { Length: > 0 } replaced)
        {
            return null;
        }

        if (!Uri.TryCreate(replaced, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https"))
        {
            throw new InvalidDataException($"{variable} must be an http or https address.");
        }

        logger.Information("{Service} requests go to {Server}", service, address.GetLeftPart(UriPartial.Authority));
        return replaced.TrimEnd('/');
    }

    private static Uri TelegramAddressOf(Func<string, string?> environment)
    {
        if (environment(TelegramAddressVariable) is not { Length: > 0 } replaced)
        {
            return new Uri("https://api.telegram.org/");
        }

        return Uri.TryCreate(replaced, UriKind.Absolute, out var address) && address.Scheme is "http" or "https"
            ? address
            : throw new InvalidDataException($"{TelegramAddressVariable} must be an http or https address.");
    }

    private static ModelRouter Providers(
        EnkiduPaths paths,
        EnkiduConfig config,
        LiveModels live,
        Secrets secrets,
        IReadOnlyDictionary<string, Uri> addresses,
        Func<string?> claudeProgram,
        ToolSchemas schemas,
        Func<Uri> toolsAddress)
    {
        var models = ProviderTable.All.ToDictionary(
            provider => provider.Name,
            provider => provider.AnthropicApi
                ? new AnthropicModel(
                    ProviderHttp, provider, addresses[provider.Name], () => secrets.Find(provider.KeyName!), paths.SecretsFile, TimeProvider.System)
                : (IChatModel)new OpenAiCompatibleModel(
                    ProviderHttp,
                    provider,
                    addresses[provider.Name],
                    () => provider.KeyName is { } name ? secrets.Find(name) : null,
                    paths.SecretsFile,
                    TimeProvider.System));
        models[ClaudeCodeModel.ProviderName] = new ClaudeCodeModel(
            () => claudeProgram() ?? throw ClaudeCli.NotInstalled(config.ClaudePath), Path.Combine(paths.StateDirectory, "claude"), schemas, toolsAddress);
        return new ModelRouter(models, live.SkipsReasoning);
    }

    private static Logger CreateLogger(EnkiduPaths paths) => new LoggerConfiguration()
        .MinimumLevel.Information()
        .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
        .WriteTo.File(
            new CompactJsonFormatter(),
            Path.Combine(paths.LogDirectory, "enkidu-.log"),
            rollingInterval: RollingInterval.Day,
            retainedFileCountLimit: LogFilesKept)
        .CreateLogger();

    private static SandboxStatus StatusOf(Sandbox sandbox) => new(
        SandboxModes.Name(sandbox.Settings.Mode),
        sandbox.Settings.Network,
        sandbox.Unavailable is null,
        sandbox.Unavailable,
        sandbox.HasLimits,
        sandbox.Settings.MemoryMegabytes,
        sandbox.Settings.Processes);

    private static void LogSandbox(Logger logger, Sandbox sandbox)
    {
        if (sandbox.Unavailable is { } reason)
        {
            logger.Information("Programs run for the model are not confined: {Reason}", reason);
        }
        else
        {
            logger.Information("Programs run for the model are confined by bwrap, {Limits}", sandbox.HasLimits ? "with limits" : "without memory and process limits");
        }
    }

    // Only what ran and how it ended: what it was given and what it said can hold the user's words.
    private static void LogRun(Logger logger, ProgramRun run) => logger.Information(
        "Ran the {Kind} {Name} in space {Space}: {Outcome} after {DurationMs} ms",
        run.Kind,
        run.Name,
        run.Space,
        run.Outcome,
        (long)run.Duration.TotalMilliseconds);

    private static void LogTurn(Logger logger, TurnReport report)
    {
        if (report.RetryIn is { } wait)
        {
            logger.Error(
                report.Error,
                "Could not work on turn {TurnId} in conversation {ConversationId}; trying again in {RetryIn}",
                report.TurnId,
                report.ConversationId,
                wait);
            return;
        }

        logger.Write(
            report.Error is null ? LogEventLevel.Information : LogEventLevel.Error,
            report.Error,
            "Turn {TurnId} in conversation {ConversationId} ended: {Status}",
            report.TurnId,
            report.ConversationId,
            report.Status);
    }

    // Eight images of 5 MiB, a third larger as base64, with room for the words and the JSON around them.
    private const long MostRequestBody = 64L * 1024 * 1024;

    private static WebApplication BuildApp(
        Logger logger,
        Func<string> token,
        int port,
        ConversationStore conversations,
        ConversationLibrary library,
        ConversationTitles? titles,
        EventLog events,
        TurnRunner turns,
        ApprovalBroker approvals,
        ModelCatalog catalog,
        LiveModels liveModels,
        EnkiduConfig config,
        LiveLimits liveLimits,
        EnkiduPaths paths,
        ContextCompactor compactor,
        ImageFiles images,
        ToolSchemas schemas,
        IReadOnlyCollection<string> toolNames,
        IReadOnlyCollection<string> builtInTools,
        TrustedTools trusted,
        TeamEditor editor,
        KnowledgeEditor knowledgeEditor,
        ChangeLog changes,
        Suggestions suggestions,
        FileCatalog files,
        SentFiles sent,
        UsageLog usage,
        McpServers mcp,
        AccountStore accounts,
        Google google,
        MicrosoftAccount microsoft,
        Secrets secrets,
        Sandbox sandbox,
        TaskStore tasks,
        TaskEditor taskEditor,
        TaskRuns taskRuns,
        TaskSchedule taskSchedule,
        WaitingApprovals waiting,
        NoticeFeed notices,
        Database database,
        ZonedTime time,
        ExtensionSet extensions,
        TelegramBot telegram,
        TelegramNotifier notifier,
        Func<string, TelegramApi> telegramProbe,
        WebParts web,
        OpenRouterMedia media,
        Func<bool> hasOpenRouterKey,
        Dictation dictation)
    {
        // An empty builder reads no appsettings files or ASPNETCORE_ variables,
        // so nothing in the surroundings can add an address beyond this machine.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(kestrel =>
        {
            kestrel.Listen(IPAddress.Loopback, port);
            // What serves HTTPS in front forwards here, so it is loopback too. The first address is the API's.
            if (web.Settings is { } settings)
            {
                kestrel.Listen(IPAddress.Loopback, settings.Port, WebGate.Mark);
            }
            // A message may carry the most images at the most size, as base64 inside JSON.
            kestrel.Limits.MaxRequestBodySize = MostRequestBody;
        });
        builder.Services.AddSerilog(logger);
        builder.Services.AddRoutingCore();
        builder.Services.ConfigureHttpJsonOptions(
            options => options.SerializerOptions.TypeInfoResolverChain.Insert(0, ContractsJsonContext.Default));
        builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = ApiProblems.AddCode);
        builder.Services.AddSingleton<IHostedService>(new ConversationShutdown(turns, taskSchedule, taskRuns, events, titles));
        builder.Services.AddToolSchemas(schemas);
        if (web.Settings is not null)
        {
            builder.Services.AddPasskeys(web);
        }
        builder.Services.AddSingleton<IHostedService>(new McpShutdown(mcp));

        var app = builder.Build();
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.UseRouting();
        var gate = web.Settings is { } served ? new WebGate(served, web.Store, web.Open, web.Confirmed, logger) : null;
        if (gate is not null)
        {
            app.Lifetime.ApplicationStopped.Register(gate.Dispose);
        }

        app.RequireBearerToken(token, schemas, gate);

        app.MapGet(ApiV1.Status, () => new ServiceStatus(
            ProductVersion.Current, ApiV1.Version, Environment.ProcessId, StatusOf(sandbox), paths.RealHome, TimeZoneEndpoints.Of(time)));
        app.MapPost(ApiV1.StopService, (HttpResponse response, IHostApplicationLifetime lifetime) =>
        {
            logger.Information("Stop requested through the API");
            // Stopping only after the response is sent lets the caller learn the request was accepted.
            response.OnCompleted(() =>
            {
                lifetime.StopApplication();
                return Task.CompletedTask;
            });
            return TypedResults.Accepted((string?)null);
        });
        app.MapToolSchemas();
        app.MapModels(catalog, liveModels);
        app.MapModelSettings(catalog, liveModels, logger);
        app.MapImageModels(media, liveModels, hasOpenRouterKey);
        app.MapSpeech(media, dictation, library, liveModels, hasOpenRouterKey, logger);
        app.MapProviders(secrets, logger);
        app.MapExtensions(extensions, paths);
        app.MapVault(new Vault(paths), logger);
        app.MapSkills(paths);
        app.MapKnowledge(paths, knowledgeEditor, taskEditor);
        app.MapChanges(changes);
        app.MapSuggestions(suggestions, paths, taskEditor);
        app.MapFiles(files, sent);
        app.MapBackup(paths, database, time);
        app.MapTelegram(telegram, notifier, secrets, telegramProbe, logger);
        var bin = new RemovedBin(paths, database, time, changes, files, tasks, trusted);
        app.MapRemoved(bin, logger);
        app.MapCustomTools(paths, builtInTools, trusted, secrets, liveLimits, time, bin, logger);
        var signIns = new AccountSignIns(accounts, time);
        app.Lifetime.ApplicationStopping.Register(() => _ = signIns.DisposeAsync());
        app.MapMcp(paths, mcp, secrets, sandbox, run => LogRun(logger, run), accounts, logger);
        var googleSignIns = new GoogleSignIns(google, time);
        app.MapAccounts(paths, accounts, signIns, googleSignIns, mcp, secrets, web, logger);
        app.MapGoogle(google, googleSignIns, mcp, web, logger);
        var microsoftSignIns = new MicrosoftSignIns(
            microsoft, time, () => ConnectedAccountEndpoints.EndServersAsync(mcp, MicrosoftAccount.Key), logger);
        app.Lifetime.ApplicationStopping.Register(() => _ = microsoftSignIns.DisposeAsync());
        app.MapMicrosoft(microsoft, microsoftSignIns, mcp, logger);
        app.MapSpaces(paths);
        app.MapAgents(paths, toolNames);
        app.MapTeam(editor);
        app.MapTasks(paths, tasks, taskEditor, taskRuns, waiting, files, notices, time);
        app.MapUsage(usage, paths, time);
        app.MapTimeZone(paths, time, logger);
        app.MapSettings(paths, config, liveLimits, port, logger);
        app.MapMemory(new MemoryFiles(paths, changes), logger);
        app.MapPermissions(paths, toolNames, mcp, logger);
        app.MapSignIn(web, time, logger);
        app.MapWeb(paths, web, secrets, logger);
        app.MapConversations(conversations, library, events, turns, approvals, catalog, () => liveModels.Default, compactor, images, paths, () => liveLimits.ChatFolder, hasOpenRouterKey, web);
        return app;
    }
}
