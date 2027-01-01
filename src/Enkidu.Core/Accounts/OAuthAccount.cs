using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Enkidu.Core.Tools;
using ModelContextProtocol.Authentication;

namespace Enkidu.Core.Accounts;

/// <summary>
/// One account signed in to with OAuth: its tokens, renewed as they run out, and the parts of it that agents may use.
/// </summary>
/// <param name="accounts">Where the sign-in is kept.</param>
/// <param name="time">The clock a token's running out is measured by.</param>
/// <param name="key">The name the sign-in is kept under.</param>
/// <param name="title">What the user reads.</param>
public abstract class OAuthAccount(AccountStore accounts, TimeProvider time, string key, string title)
{
    // Renewed this long before it runs out, so that a call is not made with one that ends on the way.
    private static readonly TimeSpan Early = TimeSpan.FromMinutes(2);

    private readonly SemaphoreSlim _renewing = new(1, 1);

    protected static HttpClient Calls { get; } =
        new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };

    public Account? Account => accounts.Find(key);

    protected abstract Uri TokenAddress { get; }

    /// <summary>Switches parts of the account on or off. Only one whose rights were granted can be on.</summary>
    public void Switch(IReadOnlyList<string> services) => accounts.Change(key, account => account with
    {
        Services = [.. AccountService.Of(key).Where(service => services.Contains(service.Id) && service.GrantedBy(account.Tokens.Scope)).Select(service => service.Id)],
    });

    /// <summary>Notes that a part was started for a chat or a task.</summary>
    public void Started(AccountService service) => accounts.Change(key, account => account with
    {
        Used = new Dictionary<string, DateTimeOffset>(account.Used ?? new Dictionary<string, DateTimeOffset>()) { [service.Id] = time.GetUtcNow() },
    });

    /// <summary>Forgets the sign-in, and tells the service to end it where it can be told.</summary>
    public virtual Task SignOutAsync(CancellationToken cancellationToken)
    {
        accounts.Remove(key);
        return Task.CompletedTask;
    }

    /// <summary>The token to call with now, renewed if it is running out.</summary>
    /// <param name="refused">A token that a call was just refused with, which is renewed however long it has left.</param>
    /// <exception cref="ToolException">There is no sign-in, or it has ended.</exception>
    public async Task<string> AccessTokenAsync(CancellationToken cancellationToken, string? refused = null)
    {
        await _renewing.WaitAsync(cancellationToken);
        try
        {
            var account = Account
                ?? throw new ToolException($"{title} is not signed in to. The user does that in the web app, under More, Accounts.");
            var tokens = account.Tokens;
            if (tokens.AccessToken != refused && tokens.ObtainedAt + TimeSpan.FromSeconds(tokens.ExpiresIn ?? 3600) - Early > time.GetUtcNow())
            {
                return tokens.AccessToken;
            }

            var form = new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["client_id"] = tokens.ClientId!,
                ["refresh_token"] = tokens.RefreshToken!,
            };
            if (tokens.ClientSecret is { } secret)
            {
                form["client_secret"] = secret;
            }

            var given = await AskAsync(form, cancellationToken);
            // A service may give a new renewing token each time, which is stored here before the access token is used.
            var renewed = Tokens(given, tokens.ClientId!, tokens.ClientSecret, Text(given, "refresh_token") ?? tokens.RefreshToken!, tokens.Scope);
            // The account as it is now, as a switch may have been changed while the service answered.
            accounts.Change(key, latest => latest with { Tokens = renewed, Ended = false });
            return renewed.AccessToken;
        }
        finally
        {
            _renewing.Release();
        }
    }

    /// <summary>A client whose every request carries the account's token.</summary>
    public HttpClient Client() => new(new Bearer(this) { InnerHandler = new SocketsHttpHandler { AllowAutoRedirect = false } });

    /// <summary>Posts a form and gives the JSON answered, whatever its status.</summary>
    protected async Task<(HttpStatusCode Status, JsonElement Given)> PostAsync(
        Uri address, Dictionary<string, string> form, CancellationToken cancellationToken)
    {
        try
        {
            using var content = new FormUrlEncodedContent(form);
            using var answered = await Calls.PostAsync(address, content, cancellationToken);
            return (answered.StatusCode, JsonElement.Parse(await answered.Content.ReadAsStringAsync(cancellationToken)));
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException
            || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new ToolException($"{title} could not be reached for the sign-in.");
        }
    }

    /// <summary>Asks for tokens, and gives what was given for them.</summary>
    protected async Task<JsonElement> AskAsync(Dictionary<string, string> form, CancellationToken cancellationToken)
    {
        var (status, given) = await PostAsync(TokenAddress, form, cancellationToken);
        if (status == HttpStatusCode.OK)
        {
            return given;
        }

        // Taken away or run out: nothing but signing in again helps.
        if (Text(given, "error") == "invalid_grant" && form["grant_type"] == "refresh_token")
        {
            accounts.End(key);
            throw new ToolException($"The sign-in to {title} has ended. The user signs in again in the web app, under More, Accounts.");
        }

        throw Refused(given);
    }

    protected ToolException Refused(JsonElement given) =>
        new($"{title} refused the sign-in: {Text(given, "error")} {Text(given, "error_description")}".TrimEnd());

    /// <summary>Keeps a new sign-in, with the parts whose rights it was granted switched on.</summary>
    protected void Keep(JsonElement given, string clientId, string? clientSecret, IReadOnlyList<string> services)
    {
        var renews = Text(given, "refresh_token")
            ?? throw new ToolException($"{title} gave no token that renews the sign-in. Sign in again.");
        var scope = Text(given, "scope") ?? "";
        var tokens = Tokens(given, clientId, clientSecret, renews, scope);
        // Only what was granted is switched on: the user can leave a right unticked on the service's page.
        var granted = AccountService.Of(key).Where(service => services.Contains(service.Id) && service.GrantedBy(scope))
            .Select(service => service.Id).ToList();
        accounts.Put(key, new Account(tokens, Who: Who(Text(given, "id_token")), Services: granted, Used: Account?.Used));
    }

    private TokenContainer Tokens(JsonElement given, string clientId, string? clientSecret, string renews, string? scope) => new()
    {
        TokenType = "Bearer",
        AccessToken = Text(given, "access_token") ?? throw new ToolException($"{title} gave no access token."),
        RefreshToken = renews,
        ExpiresIn = given.TryGetProperty("expires_in", out var seconds) && seconds.TryGetInt32(out var lasts) ? lasts : 3600,
        Scope = scope,
        ObtainedAt = time.GetUtcNow(),
        ClientId = clientId,
        ClientSecret = clientSecret,
    };

    protected static string? Text(JsonElement given, string name) =>
        given.ValueKind == JsonValueKind.Object && given.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    // Read without checking its signature, as it came from the service itself over the connection that gave the tokens.
    private static string? Who(string? identity)
    {
        if (identity?.Split('.') is not [_, var payload, _])
        {
            return null;
        }

        try
        {
            var claims = JsonElement.Parse(Encoding.UTF8.GetString(Base64Url.DecodeFromChars(payload)));
            return Text(claims, "email") ?? Text(claims, "preferred_username");
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return null;
        }
    }

    private sealed class Bearer(OAuthAccount account) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var token = await account.AccessTokenAsync(cancellationToken);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var answered = await base.SendAsync(request, cancellationToken);
            if (answered.StatusCode != HttpStatusCode.Unauthorized)
            {
                return answered;
            }

            answered.Dispose();
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await account.AccessTokenAsync(cancellationToken, token));
            return await base.SendAsync(request, cancellationToken);
        }
    }
}
