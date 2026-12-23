using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;
using ModelContextProtocol;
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

/// <summary>The MCP servers that are running: each is started when first needed and kept until the service stops or its entry changes.</summary>
/// <param name="secrets">Whose values the entries name, and whose names a started program is not given.</param>
/// <param name="sandbox">Confines a started program where the turn's mode says so.</param>
/// <param name="report">Told of each start and each call, for the service log.</param>
public sealed class McpServers(Secrets secrets, Sandbox sandbox, Action<ProgramRun>? report = null) : IAsyncDisposable
{
    private const int ConnectSeconds = 60;

    private const int StandardErrorLines = 20;

    private readonly ConcurrentDictionary<(string? Space, string Name), Running> _running = new();

    private readonly ConcurrentDictionary<(string? Space, string Name), SemaphoreSlim> _gates = new();

    private readonly ConcurrentDictionary<(string? Space, string Name), string> _failed = new();

    /// <summary>
    /// Says whether the server is running as its entry and the turn's mode say now, so that using it starts nothing. A
    /// server started confined by one chat is not running for a chat that would run it as it is, nor the other way round.
    /// </summary>
    /// <exception cref="ToolException">The mode requires a sandbox there is not.</exception>
    public bool IsRunning(McpServerDefinition server, SandboxMode? mode) =>
        _running.TryGetValue(Key(server), out var running) && IsCurrent(running, server, Confines(server, mode));

    /// <summary>Says whether the server would be started confined under the mode.</summary>
    /// <exception cref="ToolException">The mode requires a sandbox there is not.</exception>
    public bool Confines(McpServerDefinition server, SandboxMode? mode) => server.IsLocal && sandbox.Confines(mode);

    public (McpState State, string? Error, int? Tools) StateOf(McpServerDefinition server)
    {
        if (_running.TryGetValue(Key(server), out var running) && IsCurrent(running, server))
        {
            return (McpState.Running, null, running.Tools.Count);
        }

        return _failed.TryGetValue(Key(server), out var error) ? (McpState.Failed, error, null) : (McpState.NotStarted, null, null);
    }

    /// <summary>Starts the server unless it is running, and says what tools it has.</summary>
    /// <exception cref="ToolException">It could not be started, or did not answer in time.</exception>
    public async Task<IReadOnlyList<ModelContextProtocol.Protocol.Tool>> StartAsync(
        McpServerDefinition server, SandboxMode? mode, CancellationToken cancellationToken)
    {
        var confined = Confines(server, mode);
        var key = Key(server);
        var gate = _gates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (_running.TryGetValue(key, out var running))
            {
                if (IsCurrent(running, server, confined))
                {
                    return await ListAsync(server, running, cancellationToken);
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
            _running[key] = started;
            _failed.TryRemove(key, out _);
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
        McpServerDefinition server, SandboxMode? mode, string tool, JsonElement arguments, CancellationToken cancellationToken)
    {
        if (!_running.TryGetValue(Key(server), out var running) || !IsCurrent(running, server, Confines(server, mode)))
        {
            throw new ToolException(
                $"The MCP server {server.Name} is not running. Call {UseServerTool.Name} with {server.Name} to start it.");
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(server.TimeoutSeconds));
        var clock = Stopwatch.StartNew();
        var outcome = "reported an error";
        try
        {
            var result = await running.Client.CallToolAsync(
                tool,
                arguments.EnumerateObject().ToDictionary(property => property.Name, property => (object?)property.Value.Clone()),
                cancellationToken: limit.Token);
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
                running,
                $"The MCP server {server.Name} stopped: {exception.Message}. Call {UseServerTool.Name} with {server.Name} to start it again.");
        }
        finally
        {
            Report("MCP tool", server, outcome, clock, tool);
        }
    }

    public async ValueTask DisposeAsync()
    {
        var all = _running.Values.ToArray();
        _running.Clear();
        await Task.WhenAll(all.Select(EndAsync));
    }

    private async Task<IReadOnlyList<ModelContextProtocol.Protocol.Tool>> ListAsync(
        McpServerDefinition server, Running running, CancellationToken cancellationToken)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(server.TimeoutSeconds));
            var tools = await running.Client.ListToolsAsync(cancellationToken: limit.Token);
            IReadOnlyList<ModelContextProtocol.Protocol.Tool> listed = [.. tools.Select(tool => tool.ProtocolTool)];
            // The listing says how many it has now.
            _running.TryUpdate(Key(server), running with { Tools = listed }, running);
            return listed;
        }
        catch (Exception exception) when (exception is OperationCanceledException or McpException || IsGone(exception))
        {
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw await DropAsync(server, running, $"The MCP server {server.Name} stopped answering: {exception.Message}");
        }
    }

    // What stopped answering is not kept, so that the next use asks the user before it is started again.
    private async Task<ToolException> DropAsync(McpServerDefinition server, Running running, string message)
    {
        message = secrets.Redact(message);
        _running.TryRemove(new KeyValuePair<(string?, string), Running>(Key(server), running));
        _failed[Key(server)] = message;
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
        try
        {
            var print = Print(server, out var environment, out var headers);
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
                : new HttpClientTransport(new HttpClientTransportOptions
                {
                    Endpoint = server.Url!,
                    Name = server.Name,
                    AdditionalHeaders = headers,
                });
            // A program is started before the client first waits, so it is started from the thread that Processes keeps.
            client = await await Processes.StartAsync(() => McpClient.CreateAsync(
                transport,
                new McpClientOptions { ClientInfo = new Implementation { Name = "enkidu", Version = ProductVersion.Current } },
                cancellationToken: limit.Token));
            var tools = await client.ListToolsAsync(cancellationToken: limit.Token);
            return new Running(client, print, [.. tools.Select(tool => tool.ProtocolTool)], confined is not null);
        }
        catch (Exception exception)
        {
            // A program that was started is ended, whatever stopped the start, the caller giving up included.
            if (client is not null)
            {
                await EndAsync(client);
            }

            if (exception is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            if (exception is ToolException missing)
            {
                _failed[Key(server)] = missing.Message;
                throw;
            }

            string tail;
            lock (errors)
            {
                tail = errors.Count == 0 ? "" : $" It said:\n{string.Join('\n', errors)}";
            }

            var reason = exception is OperationCanceledException
                ? $"did not answer within {Processes.Seconds(ConnectSeconds)}"
                : exception.InnerException?.Message is { Length: > 0 } inner ? $"{exception.Message} ({inner})" : exception.Message;
            var message = secrets.Redact($"The MCP server {server.Name} could not be started: {reason}.{tail}");
            _failed[Key(server)] = message;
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

    private static Task EndAsync(Running running) => EndAsync(running.Client);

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

    private static (string?, string) Key(McpServerDefinition server) => (server.Space, server.Name);

    private sealed record Running(McpClient Client, string Print, IReadOnlyList<ModelContextProtocol.Protocol.Tool> Tools, bool Confined);
}
