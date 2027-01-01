using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Accounts;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;
using ModelContextProtocol;
using ModelContextProtocol.Authentication;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Enkidu.Core.Mcp;

/// <summary>What is known of a server that is not running: nothing, or why it stopped.</summary>
public enum McpState
{
    NotStarted,
    Running,
    Failed,
}

/// <summary>
/// The MCP servers that are running: each is started when first needed and kept until the service stops or its entry changes.
/// A browser for signing in runs once for each chat and task run, and is ended as well when it is not used or its run is over.
/// </summary>
/// <param name="secrets">Whose values the entries name, and whose names a started program is not given.</param>
/// <param name="sandbox">Confines a started program where the turn's mode says so.</param>
/// <param name="report">Told of each start, call and early end, for the service log.</param>
/// <param name="chatOf">Gives the chat that handed on a conversation's work, whose browser it uses; null takes each conversation as a chat of its own.</param>
/// <param name="time">The clock that a browser's being unused is measured by.</param>
/// <param name="accounts">The sign-ins a server at an address is called with.</param>
/// <param name="google">The Google account, whose parts are Google's servers.</param>
/// <param name="microsoft">The Microsoft account, whose parts are served from this process.</param>
public sealed class McpServers(
    Secrets secrets, Sandbox sandbox, Action<ProgramRun>? report = null, Func<Guid, Guid>? chatOf = null, TimeProvider? time = null,
    AccountStore? accounts = null, Google? google = null, MicrosoftAccount? microsoft = null) : IAsyncDisposable
{
    private const int ConnectSeconds = 60;

    private const int StandardErrorLines = 20;

    private const string Declinable = "This asks the user first, which cannot be done here.";

    // The one field Google's question asks for.
    private const string Confirmation = "approval_choice";

    // The call under way, for a question that a server asks about it before it answers.
    private readonly AsyncLocal<Asking?> _asking = new();

    // How long a chat's browser, with whatever it is signed in to, is kept without a call.
    private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(30);

    private static readonly TimeSpan SweepEvery = TimeSpan.FromMinutes(1);

    // The files of a browser's output that can hold text.
    private static readonly string[] TextFiles = [".json", ".log", ".md", ".txt", ".yaml", ".yml"];

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    private readonly ConcurrentDictionary<Copy, Running> _running = new();

    private readonly ConcurrentDictionary<(string? Space, string Name), SemaphoreSlim> _gates = new();

    private readonly ConcurrentDictionary<(string? Space, string Name), string> _failed = new();

    // The browsers the user has said yes to, as their entries and confinement were, so that another chat starts one unasked.
    private readonly ConcurrentDictionary<(string? Space, string Name, string Print, bool Confined), bool> _allowed = new();

    // Held while a copy is taken for use or for ending, so that one about to be called is not ended as unused.
    private readonly Lock _use = new();

    // The browsers of all chats write to one folder, where two blankings at once would trip over each other's copies.
    private readonly Lock _blanking = new();

    private Task _ending = Task.CompletedTask;

    private ITimer? _sweep;

    /// <summary>
    /// Says whether the server is running as its entry and the turn's mode say now, so that using it starts nothing. A
    /// server started confined by one chat is not running for a chat that would run it as it is, nor the other way round.
    /// </summary>
    /// <exception cref="ToolException">The mode requires a sandbox there is not.</exception>
    public bool IsRunning(McpServerDefinition server, SandboxMode? mode, Guid? conversationId = null) =>
        _running.TryGetValue(CopyOf(server, conversationId), out var running) && IsCurrent(running, server, Confines(server, mode));

    /// <summary>
    /// Says whether the user has already said yes to starting this server as it is now, which holds for a browser for signing
    /// in while the service runs: a task that uses one is not held at every run for the same question.
    /// </summary>
    /// <exception cref="ToolException">The mode requires a sandbox there is not.</exception>
    public bool IsAllowed(McpServerDefinition server, SandboxMode? mode)
    {
        var confined = Confines(server, mode);
        if (!server.SignIn)
        {
            return false;
        }

        try
        {
            return _allowed.ContainsKey((server.Space, server.Name, Print(server, out _, out _), confined));
        }
        catch (ToolException)
        {
            return false;
        }
    }

    /// <summary>Says whether the server would be started confined under the mode.</summary>
    /// <exception cref="ToolException">The mode requires a sandbox there is not.</exception>
    public bool Confines(McpServerDefinition server, SandboxMode? mode) => server.IsLocal && sandbox.Confines(mode);

    public (McpState State, string? Error, int? Tools) StateOf(McpServerDefinition server)
    {
        var running = _running
            .Where(pair => pair.Key.Space == server.Space && pair.Key.Name == server.Name)
            .Select(pair => pair.Value)
            .FirstOrDefault(copy => IsCurrent(copy, server));
        if (running is not null)
        {
            return (McpState.Running, null, running.Tools.Count);
        }

        return _failed.TryGetValue(Named(server), out var error) ? (McpState.Failed, error, null) : (McpState.NotStarted, null, null);
    }

    /// <summary>The names the tools of the running servers are called by.</summary>
    public IReadOnlyList<string> RunningToolNames() =>
        [.. _running.Values.SelectMany(running => running.Tools.Select(tool => McpTool.NameOf(running.Server.Name, tool.Name))).Distinct()];

    /// <summary>Starts the server unless it is running, and says what tools it has.</summary>
    /// <exception cref="ToolException">It could not be started, or did not answer in time.</exception>
    public async Task<IReadOnlyList<ModelContextProtocol.Protocol.Tool>> StartAsync(
        McpServerDefinition server, SandboxMode? mode, CancellationToken cancellationToken, Guid? conversationId = null)
    {
        var confined = Confines(server, mode);
        var key = CopyOf(server, conversationId);
        var gate = _gates.GetOrAdd(Named(server), _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (Take(key) is { } running)
            {
                if (IsCurrent(running, server, confined))
                {
                    var listed = await ListAsync(server, key, running, cancellationToken);
                    Allow(server, running);
                    return listed;
                }

                // Its entry or confinement changed, or it stopped: the program is ended and started as they now say.
                _running.TryRemove(key, out _);
                await EndAsync(running);
            }

            var clock = Stopwatch.StartNew();
            Running started;
            try
            {
                started = await ConnectAsync(server, mode, cancellationToken);
            }
            catch (Exception exception)
            {
                Report("MCP server", server, exception is OperationCanceledException ? "cancelled while starting" : "could not be started", clock);
                throw;
            }

            Report("MCP server", server, $"started with {started.Tools.Count} tools", clock);
            started.StartedAt = started.UsedAt = _time.GetTimestamp();
            _running[key] = started;
            _failed.TryRemove(Named(server), out _);
            Allow(server, started);
            return started.Tools;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Calls a tool of a running server.</summary>
    /// <exception cref="ToolException">The server is not running, or the call failed.</exception>
    public async Task<ToolOutput> CallAsync(
        McpServerDefinition server, SandboxMode? mode, string tool, JsonElement arguments, CancellationToken cancellationToken,
        Guid? conversationId = null, Permit? ask = null)
    {
        var key = CopyOf(server, conversationId);
        if (Take(key) is not { } running || !IsCurrent(running, server, Confines(server, mode)))
        {
            throw new ToolException(
                $"The MCP server {server.Name} is not running. Call {UseServerTool.Name} with {server.Name} to start it.");
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(server.TimeoutSeconds));
        var clock = Stopwatch.StartNew();
        var outcome = "reported an error";
        var asking = ask is null ? null : new Asking(ask, limit, AccountService.OfServer(server.Name)?.Title ?? server.Name, tool, server.TimeoutSeconds);
        _asking.Value = asking;
        try
        {
            // Google asks about a call while it is under way; for a part that is served here, the user is asked before it.
            if (running.Served is { } served && await served.QuestionAsync(tool, arguments, limit.Token) is { } question)
            {
                // The time limit of the call is not spent while the user is thinking.
                limit.CancelAfter(Timeout.InfiniteTimeSpan);
                var declined = ask is null
                    ? Declinable
                    : await ask(new ToolIntent(secrets.Redact(question), MustAsk: true, AskEvenIfGranted: true), cancellationToken);
                if (declined is not null)
                {
                    outcome = "was declined";
                    throw new ToolException(declined);
                }

                limit.CancelAfter(TimeSpan.FromSeconds(server.TimeoutSeconds));
            }

            var result = await running.Client.CallToolAsync(
                tool,
                arguments.EnumerateObject().ToDictionary(property => property.Name, property => (object?)property.Value.Clone()),
                cancellationToken: limit.Token);
            // The model is told what Enkidu tells it of any declined call, whatever the server says of it.
            if (asking?.Refusal is { } refusal)
            {
                outcome = "was declined";
                throw new ToolException(refusal);
            }

            outcome = result.IsError == true ? outcome : "answered";
            return McpResult.Of(server.Name, result);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            outcome = "timed out";
            throw new ToolException(
                $"The MCP server {server.Name} did not answer within {Processes.Seconds(server.TimeoutSeconds)}.");
        }
        catch (OperationCanceledException)
        {
            outcome = "cancelled";
            throw;
        }
        catch (McpException exception)
        {
            outcome = "refused the call";
            throw new ToolException($"The MCP server {server.Name} refused the call: {exception.Message}");
        }
        catch (Exception exception) when (IsGone(exception))
        {
            outcome = "stopped";
            throw await DropAsync(
                server,
                key,
                running,
                $"The MCP server {server.Name} stopped: {exception.Message}. Call {UseServerTool.Name} with {server.Name} to start it again.");
        }
        finally
        {
            running.UsedAt = _time.GetTimestamp();
            Report("MCP tool", server, outcome, clock, tool);
        }
    }

    /// <summary>Says whether the running server this chat uses has a tool of the name.</summary>
    public bool Offers(McpServerDefinition server, Guid? conversationId, string tool) =>
        _running.TryGetValue(CopyOf(server, conversationId), out var running) && running.Tools.Any(offered => offered.Name == tool);

    /// <summary>Ends this chat's browser for signing in, as when what its page holds cannot be vouched for.</summary>
    public Task CloseAsync(McpServerDefinition server, Guid? conversationId)
    {
        var copy = CopyOf(server, conversationId);
        return EndEarlyAsync((other, _) => other == copy, "closed after a sign-in that could not be checked");
    }

    /// <summary>Ends the browsers of a chat, as when the task run it belongs to is over.</summary>
    public Task EndChatAsync(Guid chat) => EndEarlyAsync((copy, _) => copy.Chat == chat, "ended with its task run");

    /// <summary>Ends a server that was taken out of its file, every copy of it.</summary>
    public Task EndAsync(string? space, string name) =>
        EndEarlyAsync((copy, _) => copy.Space == space && copy.Name == name, "ended as it was removed");

    /// <summary>Ends the server and forgets why it failed, so that its next use goes by a sign-in that has changed.</summary>
    public Task SignInChangedAsync(string? space, string name)
    {
        _failed.TryRemove((space, name), out _);
        return EndEarlyAsync((copy, _) => copy.Space == space && copy.Name == name, "ended as its sign-in changed");
    }

    /// <summary>Ends every browser that has gone unused for too long.</summary>
    internal Task EndIdleAsync() => EndEarlyAsync(
        (_, running) => running.SignIn && _time.GetElapsedTime(running.UsedAt) >= IdleLimit,
        $"ended after {IdleLimit.TotalMinutes:0} minutes unused");

    private Task EndEarlyAsync(Func<Copy, Running, bool> which, string outcome)
    {
        lock (_use)
        {
            var removed = _running.Where(pair => which(pair.Key, pair.Value)).Where(_running.TryRemove).ToList();
            foreach (var (copy, running) in removed)
            {
                report?.Invoke(new ProgramRun("MCP server", copy.Name, copy.Space, outcome, _time.GetElapsedTime(running.StartedAt)));
            }

            // Ended away from the lock, and kept so that a stopping service waits for it.
            var ended = Task.Run(() => Task.WhenAll(removed.Select(pair => EndAsync(pair.Value))));
            _ending = Task.WhenAll(_ending, ended);
            return ended;
        }
    }

    /// <summary>Whether the server is one that is signed in to on its own page: at an address, and given no key of the user's.</summary>
    public static bool MaySignIn(McpServerDefinition server) =>
        server.Url is not null && !server.Headers.Keys.Contains("Authorization", StringComparer.OrdinalIgnoreCase);

    private sealed class Asking(Permit ask, CancellationTokenSource limit, string server, string tool, int seconds)
    {
        public Permit Ask { get; } = ask;

        public CancellationTokenSource Limit { get; } = limit;

        public string Server { get; } = server;

        public string Tool { get; } = tool;

        public int Seconds { get; } = seconds;

        /// <summary>Why the call may not go on, once the user has been asked; null for a yes.</summary>
        public string? Refusal { get; set; }
    }

    private HttpClientTransport OfGoogle(McpServerDefinition server)
    {
        var service = AccountService.OfServer(server.Name);
        if (google is null || service is null)
        {
            throw new ToolException($"The MCP server {server.Name} cannot be started here.");
        }

        return new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = google.AddressOf(service), Name = server.Name }, google.Client(), ownsHttpClient: true);
    }

    private MicrosoftServer Serve(McpServerDefinition server) =>
        microsoft is null || AccountService.OfServer(server.Name) is null
            ? throw new ToolException($"The MCP server {server.Name} cannot be started here.")
            : MicrosoftServer.Start(microsoft, server.Name, () => _time.LocalTimeZone);

    // Only where there is a sign-in already: one is made by the user in the web app, never by a chat or a task.
    private ClientOAuthOptions? SignedInTo(McpServerDefinition server)
    {
        if (accounts is not { } kept || !MaySignIn(server) || kept.Find(server.Url!) is null)
        {
            return null;
        }

        return new ClientOAuthOptions
        {
            // Asked for by the client, and used only when signing in, which is not done from here.
            RedirectUri = new Uri("http://127.0.0.1/oauth/callback"),
            TokenCache = kept.TokensFor(server.Url!),
            AuthorizationCallbackHandler = (_, _) =>
            {
                kept.End(server.Url!);
                throw new ToolException(
                    $"The sign-in to the MCP server {server.Name} has ended. The user signs in again in the web app, on the server's screen under Skills and tools.");
            },
        };
    }

    // Google asks about a call while it is under way, and the user answers on a card as for any call: never the model.
    private async ValueTask<ElicitResult> AnswerAsync(ElicitRequestParams? request, CancellationToken cancellationToken)
    {
        if (_asking.Value is not { } asking || request?.RequestedSchema?.Properties.ContainsKey(Confirmation) != true)
        {
            return new ElicitResult { Action = "decline" };
        }

        // The time limit of the call is not spent while the user is thinking.
        asking.Limit.CancelAfter(Timeout.InfiniteTimeSpan);
        // send_message of Gmail reads as "Send message with Gmail".
        var does = asking.Tool.Replace('_', ' ');
        asking.Refusal = await asking.Ask(
            new ToolIntent(
                $"{char.ToUpperInvariant(does[0])}{does[1..]} with {asking.Server}\n\n{secrets.Redact(request.Message)}",
                MustAsk: true, AskEvenIfGranted: true),
            cancellationToken);
        asking.Limit.CancelAfter(TimeSpan.FromSeconds(asking.Seconds));

        // Only a yes or a no to this call is ever answered: never a choice that stops Google asking.
        return new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, JsonElement>
            {
                [Confirmation] = JsonSerializer.SerializeToElement(asking.Refusal is null ? "ALLOW_ONCE" : "DENY_ONCE"),
            },
        };
    }

    private static bool AsksToSignIn(Exception exception) =>
        exception is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized }
        || (exception.InnerException is { } inner && AsksToSignIn(inner));

    public async ValueTask DisposeAsync()
    {
        Running[] all;
        Task ending;
        lock (_use)
        {
            _sweep?.Dispose();
            all = [.. _running.Values];
            _running.Clear();
            ending = _ending;
        }

        await Task.WhenAll(all.Select(EndAsync).Append(ending));
    }

    private static (string? Space, string Name) Named(McpServerDefinition server) => (server.Space, server.Name);

    // A browser for signing in has a copy for each chat; every other server has the one.
    private Copy CopyOf(McpServerDefinition server, Guid? conversationId) => new(
        server.Space,
        server.Name,
        server.SignIn && conversationId is { } conversation ? chatOf?.Invoke(conversation) ?? conversation : null);

    // Taking a copy to use it counts as use in the same step, so that the two cannot come apart.
    private Running? Take(Copy copy)
    {
        lock (_use)
        {
            if (!_running.TryGetValue(copy, out var running))
            {
                return null;
            }

            running.UsedAt = _time.GetTimestamp();
            return running;
        }
    }

    // Remembers the user's yes to a browser for signing in, and sees to it that those unused are ended.
    private void Allow(McpServerDefinition server, Running running)
    {
        if (!server.SignIn)
        {
            return;
        }

        _allowed[(server.Space, server.Name, running.Print, running.Confined)] = true;
        lock (_use)
        {
            _sweep ??= _time.CreateTimer(_ => _ = EndIdleAsync(), null, SweepEvery, SweepEvery);
        }
    }

    // One that failed is asked about again, as any server is.
    private void Forget(McpServerDefinition server)
    {
        foreach (var allowed in _allowed.Keys.Where(key => key.Space == server.Space && key.Name == server.Name))
        {
            _allowed.TryRemove(allowed, out _);
        }
    }

    private async Task<IReadOnlyList<ModelContextProtocol.Protocol.Tool>> ListAsync(
        McpServerDefinition server, Copy copy, Running running, CancellationToken cancellationToken)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(server.TimeoutSeconds));
            var tools = await running.Client.ListToolsAsync(cancellationToken: limit.Token);
            IReadOnlyList<ModelContextProtocol.Protocol.Tool> listed = [.. tools.Select(tool => tool.ProtocolTool)];
            // The listing says how many it has now.
            running.Tools = listed;
            return listed;
        }
        catch (Exception exception) when (exception is OperationCanceledException or McpException || IsGone(exception))
        {
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw await DropAsync(server, copy, running, $"The MCP server {server.Name} stopped answering: {exception.Message}");
        }
    }

    // What stopped answering is not kept, so that the next use asks the user before it is started again.
    private async Task<ToolException> DropAsync(McpServerDefinition server, Copy copy, Running running, string message)
    {
        message = secrets.Redact(message);
        _running.TryRemove(new KeyValuePair<Copy, Running>(copy, running));
        _failed[Named(server)] = message;
        Forget(server);
        await EndAsync(running);
        return new ToolException(message);
    }

    // A server at an address that fails answers with an HTTP error; a program that ended leaves a broken pipe.
    private static bool IsGone(Exception exception) =>
        exception is IOException or InvalidOperationException or ObjectDisposedException or HttpRequestException;

    private void Report(string kind, McpServerDefinition server, string outcome, Stopwatch clock, string? tool = null) =>
        report?.Invoke(new ProgramRun(kind, tool is null ? server.Name : McpTool.NameOf(server.Name, tool), server.Space, outcome, clock.Elapsed));

    private async Task<Running> ConnectAsync(McpServerDefinition server, SandboxMode? mode, CancellationToken cancellationToken)
    {
        var errors = new Queue<string>();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(ConnectSeconds));
        McpClient? client = null;
        MicrosoftServer? served = null;
        try
        {
            var print = Print(server, out var environment, out var headers);
            // Unconfined it starts in a folder of its own, not in whatever folder the service was started in.
            var start = Confines(server, mode) ? null : server.StartIn;
            if (start is not null)
            {
                Directory.CreateDirectory(start);
            }

            // Windows looks for a program in the folder it is called from first, where a download may have left one.
            if (OperatingSystem.IsWindows())
            {
                environment.TryAdd("NoDefaultCurrentDirectoryInExePath", "1");
            }

            // Confined, it can change only the folders its entry lists, and starts in the first.
            var confined = server.Command is { } program
                ? sandbox.Wrap(program, server.Arguments, mode, new SandboxReach(server.Network, server.Folders ?? [], server.Folders?.FirstOrDefault()))
                : null;
            IClientTransport transport = server.Command is { } command
                ? new StdioClientTransport(new StdioClientTransportOptions
                {
                    Command = confined?.Program ?? command,
                    Arguments = [.. confined?.Arguments ?? server.Arguments],
                    Name = server.Name,
                    WorkingDirectory = start,
                    EnvironmentVariables = environment,
                    StandardErrorLines = line =>
                    {
                        lock (errors)
                        {
                            errors.Enqueue(line);
                            if (errors.Count > StandardErrorLines)
                            {
                                errors.Dequeue();
                            }
                        }
                    },
                })
                : server.Account == MicrosoftAccount.Key
                    ? (served = Serve(server)).Transport
                    : server.Account is null
                    ? new HttpClientTransport(new HttpClientTransportOptions
                    {
                        Endpoint = server.Url!,
                        Name = server.Name,
                        AdditionalHeaders = headers,
                        OAuth = SignedInTo(server),
                    })
                    : OfGoogle(server);
            var options = new McpClientOptions { ClientInfo = new Implementation { Name = "enkidu", Version = ProductVersion.Current } };
            if (server.Account is not null)
            {
                options.Capabilities = new ClientCapabilities { Elicitation = new ElicitationCapability { Form = new() } };
                options.Handlers.ElicitationHandler = AnswerAsync;
            }
            // A program is started before the client first waits, so it is started from the thread that Processes keeps.
            client = await await Processes.StartAsync(() => McpClient.CreateAsync(transport, options, cancellationToken: limit.Token));
            var tools = await client.ListToolsAsync(cancellationToken: limit.Token);
            if (server.Account is not null)
            {
                var account = server.Account == Google.Key ? (OAuthAccount)google! : microsoft!;
                account.Started(AccountService.OfServer(server.Name)!);
            }
            return new Running(client, print, [.. tools.Select(tool => tool.ProtocolTool)], confined is not null, server) { Served = served };
        }
        catch (Exception exception)
        {
            // A program that was started is ended, whatever stopped the start, the caller giving up included.
            if (client is not null)
            {
                await EndAsync(client);
            }

            if (served is not null)
            {
                await served.DisposeAsync();
            }

            if (exception is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            if (exception is ToolException missing)
            {
                _failed[Named(server)] = missing.Message;
                Forget(server);
                throw;
            }

            string tail;
            lock (errors)
            {
                tail = errors.Count == 0 ? "" : $" It said:\n{string.Join('\n', errors)}";
            }

            if (MaySignIn(server) && AsksToSignIn(exception))
            {
                var ask = $"The MCP server {server.Name} asks you to sign in. The user does that in the web app, on the server's screen under Skills and tools.";
                _failed[Named(server)] = ask;
                Forget(server);
                throw new ToolException(ask);
            }

            var reason = exception is OperationCanceledException
                ? $"did not answer within {Processes.Seconds(ConnectSeconds)}"
                : exception.InnerException?.Message is { Length: > 0 } inner ? $"{exception.Message} ({inner})" : exception.Message;
            var message = secrets.Redact($"The MCP server {server.Name} could not be started: {reason}.{tail}");
            _failed[Named(server)] = message;
            Forget(server);
            throw new ToolException(message);
        }
    }

    // Everything that decides how the server runs, so that a changed entry or secret starts it afresh.
    private string Print(McpServerDefinition server, out Dictionary<string, string?> environment, out Dictionary<string, string> headers)
    {
        environment = [];
        headers = [];
        try
        {
            // The program has the user's rights, but of the keys that Enkidu was given only the ones named for it.
            foreach (var name in secrets.Names())
            {
                environment[name] = null;
            }

            foreach (var (name, value) in server.Environment)
            {
                environment[name] = McpConfig.Expand(value, secrets);
            }

            foreach (var (name, value) in server.Headers)
            {
                headers[name] = McpConfig.Expand(value, secrets);
            }
        }
        catch (ToolException exception)
        {
            throw new ToolException($"The MCP server {server.Name} {exception.Message}");
        }

        var text = new StringBuilder()
            .Append(server.Command).Append('\0').Append(server.Url).Append('\0')
            .AppendJoin('\u0001', server.Arguments).Append('\0')
            .Append(server.Network).Append('\0')
            .AppendJoin('\u0001', server.Folders ?? []).Append('\0')
            // The names kept from the program are left out, so that an unrelated line added to secrets.env changes nothing.
            .AppendJoin('\u0001', environment.Where(pair => pair.Value is not null).OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}={pair.Value}")).Append('\0')
            .AppendJoin('\u0001', headers.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}={pair.Value}"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    // Null for confined matches either way, as when listing what runs.
    private bool IsCurrent(Running running, McpServerDefinition server, bool? confined = null)
    {
        try
        {
            return !running.Client.Completion.IsCompleted
                && Print(server, out _, out _) == running.Print
                && (confined is null || running.Confined == confined);
        }
        catch (ToolException)
        {
            return false;
        }
    }

    private async Task EndAsync(Running running)
    {
        await EndAsync(running.Client);
        if (running.Served is { } served)
        {
            await served.DisposeAsync();
        }

        // Once the program is gone, so that nothing it was still writing is missed.
        BlankOutput(running.Server);
    }

    /// <summary>
    /// Blanks vault passwords in the text files a browser for signing in has written, since a page may log what is typed
    /// into it. A link is left alone: the browser can write to the folder, and must not steer this to a file elsewhere.
    /// </summary>
    public void BlankOutput(McpServerDefinition server)
    {
        if (!server.SignIn || server.OutputDirectory is not { } folder || !Directory.Exists(folder))
        {
            return;
        }

        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var missed = false;
        lock (_blanking)
        {
            try
            {
                // Listed first, since rewriting a file changes the folder being listed.
                foreach (var file in Directory.EnumerateFiles(folder, "*", options).ToList())
                {
                    if (TextFiles.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
                    {
                        missed |= !Blanked(file);
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                missed = true;
            }
        }

        if (missed)
        {
            report?.Invoke(new ProgramRun("MCP server", server.Name, server.Space, "left files that could not be blanked", TimeSpan.Zero));
        }
    }

    // One file that will not be read or written is left, and the others are still blanked.
    private bool Blanked(string file)
    {
        try
        {
            var text = SharedFile.ReadAllText(file);
            var blanked = secrets.Redact(text);
            if (blanked != text)
            {
                OwnerOnlyFile.Write(file, blanked);
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
    }

    private static async Task EndAsync(McpClient client)
    {
        try
        {
            await client.DisposeAsync();
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or ObjectDisposedException or McpException)
        {
            // It is being put away, and a program that is already gone has nothing to say.
        }
    }

    /// <param name="Chat">The chat whose own browser this is; null for a server that everyone uses.</param>
    private sealed record Copy(string? Space, string Name, Guid? Chat);

    private sealed class Running(
        McpClient client, string print, IReadOnlyList<ModelContextProtocol.Protocol.Tool> tools, bool confined, McpServerDefinition server)
    {
        public McpClient Client => client;

        /// <summary>The server itself, where it runs in this process.</summary>
        public MicrosoftServer? Served { get; init; }

        public string Print => print;

        public bool Confined => confined;

        public McpServerDefinition Server => server;

        public bool SignIn => server.SignIn;

        public IReadOnlyList<ModelContextProtocol.Protocol.Tool> Tools { get; set; } = tools;

        public long StartedAt { get; set; }

        public long UsedAt { get; set; }
    }
}
