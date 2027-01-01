using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Enkidu.Core.Accounts;
using Enkidu.Core.Tools;

namespace Enkidu.Service;

/// <summary>The sign-ins to Google under way: each waits for the browser to come back with its <c>state</c>.</summary>
internal sealed class GoogleSignIns(Google google, TimeProvider time)
{
    // How long the user has to sign in.
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<string, Flow> _waiting = new(StringComparer.Ordinal);

    /// <summary>Begins, and gives the page the user signs in on. A second beginning takes the place of the first.</summary>
    public Uri Start(string clientId, string clientSecret, IReadOnlyList<AccountService> services, Uri back)
    {
        _waiting.Clear();
        var state = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        _waiting[state] = new Flow(clientId, clientSecret, verifier, back, [.. services.Select(service => service.Id)], time.GetUtcNow() + Limit);
        var challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return google.SignInPage(clientId, back, services, state, challenge);
    }

    /// <summary>Takes what the browser was sent back with, and finishes the sign-in it belongs to.</summary>
    /// <returns>Whether a sign-in to Google waited for this answer.</returns>
    /// <exception cref="ToolException">It was refused, came too late or could not be completed.</exception>
    public async Task<bool> FinishAsync(string state, string? code, string? refusal, CancellationToken cancellationToken)
    {
        if (!_waiting.TryRemove(state, out var flow))
        {
            return false;
        }

        if (time.GetUtcNow() > flow.Until)
        {
            throw new ToolException("This sign-in took too long. Start it again in Enkidu.");
        }

        if (code is null)
        {
            throw new ToolException($"Google was not signed in to: {refusal ?? "no code came back"}.");
        }

        await google.SignInAsync(flow.ClientId, flow.ClientSecret, code, flow.Verifier, flow.Back, flow.Services, cancellationToken);
        return true;
    }

    private sealed record Flow(
        string ClientId, string ClientSecret, string Verifier, Uri Back, IReadOnlyList<string> Services, DateTimeOffset Until);
}
