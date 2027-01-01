using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Enkidu.Core.Tools;
using ModelContextProtocol.Authentication;

namespace Enkidu.Core.Accounts;

/// <summary>
/// The one Google account: signing in with the client the user made in a project of their own, and the access token its
/// MCP servers are called with, renewed as it runs out.
/// </summary>
/// <param name="accounts">Where the sign-in is kept.</param>
/// <param name="time">The clock a token's running out is measured by.</param>
/// <param name="standIn">An address that stands in for all of Google's, for tests; null for Google itself.</param>
public sealed class Google(AccountStore accounts, TimeProvider time, string? standIn = null)
{
    /// <summary>The name the sign-in is kept under.</summary>
    public const string Key = "google";

    // Renewed this long before it runs out, so that a call is not made with one that ends on the way.
    private static readonly TimeSpan Early = TimeSpan.FromMinutes(2);

    private static readonly SemaphoreSlim Renewing = new(1, 1);

    private static readonly HttpClient Calls = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };

    public Account? Account => accounts.Find(Key);

    private Uri TokenAddress => new(standIn is null ? "https://oauth2.googleapis.com/token" : $"{standIn}/token");

    /// <summary>Where the server of a part of the account is called.</summary>
    public Uri AddressOf(GoogleService service)
    {
        var host = service.Id switch { "gmail" => "gmailmcp", "drive" => "drivemcp", _ => "calendarmcp" };
        return new Uri(standIn is null ? $"https://{host}.googleapis.com/mcp/v1" : $"{standIn}/{service.Id}/mcp/v1");
    }

    /// <summary>The page the user signs in on.</summary>
    /// <param name="challenge">The hash of the secret that the code is later exchanged with.</param>
    public Uri SignInPage(string clientId, Uri back, IEnumerable<GoogleService> services, string state, string challenge)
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
        var renews = Text(given, "refresh_token")
            ?? throw new ToolException("Google gave no token that renews the sign-in. Sign in again.");
        var scope = Text(given, "scope") ?? "";
        var tokens = Tokens(given, clientId, clientSecret, renews, scope);
        // Only what Google granted is switched on: the user can leave a right unticked on its page.
        var granted = services.Where(id => Granted(scope, GoogleService.All.First(service => service.Id == id))).ToList();
        accounts.Put(Key, new Account(tokens, Who: Email(Text(given, "id_token")), Services: granted, Used: Account?.Used));
    }

    /// <summary>Whether the sign-in holds the rights a part of the account needs.</summary>
    public static bool Granted(string? scope, GoogleService service)
    {
        var held = (scope ?? "").Split(' ');
        return service.Scopes.All(held.Contains);
    }

    /// <summary>Switches parts of the account on or off. Only one whose rights were granted can be on.</summary>
    public void Switch(IReadOnlyList<string> services) => accounts.Change(Key, account => account with
    {
        Services = [.. GoogleService.All.Where(service => services.Contains(service.Id) && Granted(account.Tokens.Scope, service)).Select(service => service.Id)],
    });

    public void Started(GoogleService service) => accounts.Change(Key, account => account with
    {
        Used = new Dictionary<string, DateTimeOffset>(account.Used ?? new Dictionary<string, DateTimeOffset>()) { [service.Id] = time.GetUtcNow() },
    });

    /// <summary>Forgets the sign-in, and tells Google to end it where Google can be reached.</summary>
    public async Task SignOutAsync(CancellationToken cancellationToken)
    {
        var token = Account?.Tokens.RefreshToken;
        accounts.Remove(Key);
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

    /// <summary>The token to call with now, renewed if it is running out.</summary>
    /// <param name="refused">A token that a call was just refused with, which is renewed however long it has left.</param>
    /// <exception cref="ToolException">There is no sign-in, or it has ended.</exception>
    public async Task<string> AccessTokenAsync(CancellationToken cancellationToken, string? refused = null)
    {
        await Renewing.WaitAsync(cancellationToken);
        try
        {
            var account = Account ?? throw new ToolException("Google is not signed in to. The user does that in the web app, under More, Accounts.");
            var tokens = account.Tokens;
            if (tokens.AccessToken != refused && tokens.ObtainedAt + TimeSpan.FromSeconds(tokens.ExpiresIn ?? 3600) - Early > time.GetUtcNow())
            {
                return tokens.AccessToken;
            }

            var given = await AskAsync(
                new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["client_id"] = tokens.ClientId!,
                    ["client_secret"] = tokens.ClientSecret!,
                    ["refresh_token"] = tokens.RefreshToken!,
                },
                cancellationToken);
            var renewed = Tokens(given, tokens.ClientId!, tokens.ClientSecret!, Text(given, "refresh_token") ?? tokens.RefreshToken!, tokens.Scope);
            // The account as it is now, as a switch may have been changed while Google answered.
            accounts.Change(Key, latest => latest with { Tokens = renewed, Ended = false });
            return renewed.AccessToken;
        }
        finally
        {
            Renewing.Release();
        }
    }

    /// <summary>A client whose every request carries the account's token.</summary>
    public HttpClient Client() => new(new Bearer(this) { InnerHandler = new SocketsHttpHandler { AllowAutoRedirect = false } });

    private async Task<JsonElement> AskAsync(Dictionary<string, string> form, CancellationToken cancellationToken)
    {
        JsonElement given;
        HttpStatusCode status;
        try
        {
            using var content = new FormUrlEncodedContent(form);
            using var answered = await Calls.PostAsync(TokenAddress, content, cancellationToken);
            status = answered.StatusCode;
            given = JsonElement.Parse(await answered.Content.ReadAsStringAsync(cancellationToken));
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException
            || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new ToolException("Google could not be reached for the sign-in.");
        }

        if (status == HttpStatusCode.OK)
        {
            return given;
        }

        // Taken away or run out: nothing but signing in again helps.
        var error = Text(given, "error") ?? "";
        if (error == "invalid_grant" && form["grant_type"] == "refresh_token")
        {
            accounts.Change(Key, account => account with { Ended = true });
            throw new ToolException("The sign-in to Google has ended. The user signs in again in the web app, under More, Accounts.");
        }

        throw new ToolException($"Google refused the sign-in: {error} {Text(given, "error_description")}".TrimEnd());
    }

    private TokenContainer Tokens(JsonElement given, string clientId, string clientSecret, string renews, string? scope) => new()
    {
        TokenType = "Bearer",
        AccessToken = Text(given, "access_token") ?? throw new ToolException("Google gave no access token."),
        RefreshToken = renews,
        ExpiresIn = given.TryGetProperty("expires_in", out var seconds) && seconds.TryGetInt32(out var lasts) ? lasts : 3600,
        Scope = scope,
        ObtainedAt = time.GetUtcNow(),
        ClientId = clientId,
        ClientSecret = clientSecret,
    };

    private static string? Text(JsonElement given, string name) =>
        given.ValueKind == JsonValueKind.Object && given.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    // Read without checking its signature, as it came from Google itself over the connection that gave the tokens.
    private static string? Email(string? identity)
    {
        if (identity?.Split('.') is not [_, var payload, _])
        {
            return null;
        }

        try
        {
            return Text(JsonElement.Parse(Encoding.UTF8.GetString(Base64Url.DecodeFromChars(payload))), "email");
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return null;
        }
    }

    private sealed class Bearer(Google google) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var token = await google.AccessTokenAsync(cancellationToken);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var answered = await base.SendAsync(request, cancellationToken);
            if (answered.StatusCode != HttpStatusCode.Unauthorized)
            {
                return answered;
            }

            answered.Dispose();
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await google.AccessTokenAsync(cancellationToken, token));
            return await base.SendAsync(request, cancellationToken);
        }
    }
}
