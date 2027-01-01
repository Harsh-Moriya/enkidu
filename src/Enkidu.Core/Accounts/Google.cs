using Enkidu.Core.Tools;

namespace Enkidu.Core.Accounts;

/// <summary>
/// The one Google account, signed in to with the client the user made in a project of their own. Its parts are Google's MCP
/// servers.
/// </summary>
/// <param name="accounts">Where the sign-in is kept.</param>
/// <param name="time">The clock a token's running out is measured by.</param>
/// <param name="standIn">An address that stands in for all of Google's, for tests; null for Google itself.</param>
public sealed class Google(AccountStore accounts, TimeProvider time, string? standIn = null)
    : OAuthAccount(accounts, time, Key, "Google")
{
    /// <summary>The name the sign-in is kept under.</summary>
    public const string Key = "google";

    protected override Uri TokenAddress => new(standIn is null ? "https://oauth2.googleapis.com/token" : $"{standIn}/token");

    /// <summary>Where the server of a part of the account is called.</summary>
    public Uri AddressOf(AccountService service)
    {
        var host = service.Id switch { "gmail" => "gmailmcp", "drive" => "drivemcp", _ => "calendarmcp" };
        return new Uri(standIn is null ? $"https://{host}.googleapis.com/mcp/v1" : $"{standIn}/{service.Id}/mcp/v1");
    }

    /// <summary>The page the user signs in on.</summary>
    /// <param name="challenge">The hash of the secret that the code is later exchanged with.</param>
    public Uri SignInPage(string clientId, Uri back, IEnumerable<AccountService> services, string state, string challenge)
    {
        var asked = new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["redirect_uri"] = back.AbsoluteUri,
            ["response_type"] = "code",
            ["scope"] = string.Join(' ', ["openid", "email", .. services.SelectMany(service => service.Scopes)]),
            // Both are needed for a token that renews the access, also on signing in a second time.
            ["access_type"] = "offline",
            ["prompt"] = "consent",
            ["state"] = state,
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
        };
        var page = standIn is null ? "https://accounts.google.com/o/oauth2/v2/auth" : $"{standIn}/o/oauth2/v2/auth";
        return new Uri($"{page}?{string.Join('&', asked.Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}"))}");
    }

    /// <summary>Exchanges the code the browser came back with, and keeps what it gives.</summary>
    /// <exception cref="ToolException">Google refused it.</exception>
    public async Task SignInAsync(
        string clientId, string clientSecret, string code, string verifier, Uri back, IReadOnlyList<string> services,
        CancellationToken cancellationToken)
    {
        var given = await AskAsync(
            new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["code"] = code,
                ["code_verifier"] = verifier,
                ["redirect_uri"] = back.AbsoluteUri,
            },
            cancellationToken);
        Keep(given, clientId, clientSecret, services);
    }

    /// <summary>Forgets the sign-in, and tells Google to end it where Google can be reached.</summary>
    public override async Task SignOutAsync(CancellationToken cancellationToken)
    {
        var token = Account?.Tokens.RefreshToken;
        await base.SignOutAsync(cancellationToken);
        if (token is null)
        {
            return;
        }

        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token });
            using var answered = await Calls.PostAsync(
                standIn is null ? "https://oauth2.googleapis.com/revoke" : $"{standIn}/revoke", content, cancellationToken);
        }
        // Forgotten here all the same; the user can take the access away on Google's own page.
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
        }
    }
}
