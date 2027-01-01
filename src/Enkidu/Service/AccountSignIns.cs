using System.Collections.Concurrent;
using Enkidu.Core;
using Enkidu.Core.Accounts;
using Enkidu.Core.Tools;
using Microsoft.AspNetCore.WebUtilities;
using ModelContextProtocol.Authentication;
using ModelContextProtocol.Client;

namespace Enkidu.Service;

/// <summary>
/// The sign-ins under way. Each calls the server, is sent to its sign-in page, and waits for the browser to be sent back
/// with the code it then exchanges for tokens. Nothing is stored unless that succeeds, so that a sign-in given up leaves
/// what was there.
/// </summary>
internal sealed class AccountSignIns(AccountStore accounts, TimeProvider time) : IAsyncDisposable
{
    // How long the user has to sign in.
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan ReachLimit = TimeSpan.FromSeconds(60);

    // By the value the server sends back, which the client chose at random and which only the user was given.
    private readonly ConcurrentDictionary<string, Flow> _waiting = new(StringComparer.Ordinal);

    private readonly CancellationTokenSource _stopping = new();

    /// <summary>Begins, and gives the page the user signs in on.</summary>
    /// <exception cref="ToolException">The server could not be reached, or asks for no sign-in.</exception>
    public async Task<Uri> StartAsync(Uri server, Uri back)
    {
        // A second beginning takes the place of the first, whose page was left.
        foreach (var earlier in _waiting.Where(pair => pair.Value.Server == server).ToArray())
        {
            if (_waiting.TryRemove(earlier.Key, out var flow))
            {
                flow.Answer.TrySetCanceled();
            }
        }

        var begun = new Flow(server);
        begun.Work = SignInAsync(begun, back);
        using var reached = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
        var first = await Task.WhenAny(begun.Page.Task, begun.Work, Task.Delay(ReachLimit, time, reached.Token));
        await reached.CancelAsync();
        if (first == begun.Page.Task)
        {
            return await begun.Page.Task;
        }

        if (first != begun.Work)
        {
            begun.Answer.TrySetCanceled();
            throw new ToolException("The server did not answer in time.");
        }

        await begun.Work;
        throw new ToolException("The server asks for no sign-in.");
    }

    /// <summary>Takes what the browser was sent back with, and finishes the sign-in it belongs to.</summary>
    /// <returns>The server signed in to, or null when nothing waits for this answer.</returns>
    /// <exception cref="ToolException">The sign-in was refused or could not be completed.</exception>
    public async Task<Uri?> FinishAsync(string state, string? code, string? issuer, string? refusal)
    {
        if (!_waiting.TryRemove(state, out var flow))
        {
            return null;
        }

        if (code is null)
        {
            flow.Answer.TrySetCanceled();
            throw new ToolException($"It was not signed in to: {refusal ?? "no code came back"}.");
        }

        flow.Answer.TrySetResult(new AuthorizationResult { Code = code, State = state, Iss = issuer });
        await flow.Work;
        return flow.Server;
    }

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync();
        _stopping.Dispose();
    }

    private async Task SignInAsync(Flow flow, Uri back)
    {
        var held = new Held();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
        limit.CancelAfter(Limit);
        try
        {
            var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = flow.Server,
                ConnectionTimeout = Limit,
                OAuth = new ClientOAuthOptions
                {
                    RedirectUri = back,
                    TokenCache = held,
                    DynamicClientRegistration = new DynamicClientRegistrationOptions { ClientName = "Enkidu" },
                    AuthorizationCallbackHandler = (asked, cancellationToken) =>
                    {
                        var state = QueryHelpers.ParseQuery(asked.AuthorizationUri.Query)["state"].ToString();
                        _waiting[state] = flow;
                        flow.Page.TrySetResult(asked.AuthorizationUri);
                        return flow.Answer.Task.WaitAsync(cancellationToken);
                    },
                },
            });
            await using var client = await McpClient.CreateAsync(
                transport, new McpClientOptions { InitializationTimeout = Limit }, cancellationToken: limit.Token);
            await client.ListToolsAsync(cancellationToken: limit.Token);
            accounts.Save(flow.Server, held.Tokens ?? throw new ToolException("The server asks for no sign-in."));
        }
        catch (Exception exception) when (exception is not ToolException)
        {
            throw new ToolException($"The sign-in could not be completed: {exception.Message}");
        }
    }

    private sealed class Flow(Uri server)
    {
        public Uri Server { get; } = server;

        public TaskCompletionSource<Uri> Page { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<AuthorizationResult?> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Work { get; set; } = Task.CompletedTask;
    }

    private sealed class Held : ITokenCache
    {
        public TokenContainer? Tokens { get; private set; }

        public ValueTask StoreTokensAsync(TokenContainer tokens, CancellationToken cancellationToken)
        {
            Tokens = tokens;
            return ValueTask.CompletedTask;
        }

        public ValueTask<TokenContainer?> GetTokensAsync(CancellationToken cancellationToken) => ValueTask.FromResult(Tokens);
    }
}
