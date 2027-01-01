using System.Net;
using System.Text.Json;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Accounts;

/// <summary>A code to type on Microsoft's page, and what is asked with until the user has.</summary>
/// <param name="Interval">How long to wait between two askings.</param>
public sealed record DeviceCode(string Code, string UserCode, Uri Page, DateTimeOffset Until, TimeSpan Interval);

/// <summary>
/// The one personal Microsoft account, signed in to with a code typed on Microsoft's page, and the application the user
/// registered. It needs no secret and no address to come back to. Its parts are served by Enkidu itself.
/// </summary>
/// <param name="accounts">Where the sign-in is kept.</param>
/// <param name="time">The clock a token's running out is measured by.</param>
/// <param name="standIn">An address that stands in for all of Microsoft's, for tests; null for Microsoft itself.</param>
public sealed class MicrosoftAccount(AccountStore accounts, TimeProvider time, string? standIn = null)
    : OAuthAccount(accounts, time, Key, "Microsoft")
{
    /// <summary>The name the sign-in is kept under.</summary>
    public const string Key = "microsoft";

    private readonly TimeProvider _time = time;

    private string Authority => standIn is null ? "https://login.microsoftonline.com/consumers/oauth2/v2.0" : $"{standIn}/consumers/oauth2/v2.0";

    protected override Uri TokenAddress => new($"{Authority}/token");

    /// <summary>Where Microsoft Graph, which holds the mail and the calendar, is called.</summary>
    public string Graph => standIn is null ? "https://graph.microsoft.com/v1.0" : $"{standIn}/v1.0";

    /// <summary>Asks for a code for the user to type.</summary>
    /// <exception cref="ToolException">Microsoft refused it.</exception>
    public async Task<DeviceCode> BeginAsync(string clientId, IReadOnlyList<string> services, CancellationToken cancellationToken)
    {
        var scopes = AccountService.Of(Key).Where(service => services.Contains(service.Id)).SelectMany(service => service.Scopes);
        var (status, given) = await PostAsync(
            new Uri($"{Authority}/devicecode"),
            new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                // offline_access is what gives a token that renews the sign-in.
                ["scope"] = string.Join(' ', ["openid", "email", "profile", "offline_access", .. scopes]),
            },
            cancellationToken);
        if (status != HttpStatusCode.OK
            || Text(given, "device_code") is not { } code
            || Text(given, "user_code") is not { } typed
            || !Uri.TryCreate(Text(given, "verification_uri"), UriKind.Absolute, out var page)
            || page.Scheme is not ("https" or "http"))
        {
            throw Refused(given);
        }

        return new DeviceCode(code, typed, page, _time.GetUtcNow() + TimeSpan.FromSeconds(Number(given, "expires_in", 900)),
            TimeSpan.FromSeconds(Number(given, "interval", 5)));
    }

    /// <summary>Asks whether the user has typed the code and agreed, and keeps the sign-in if so.</summary>
    /// <returns>How long to wait before asking again; null once signed in.</returns>
    /// <exception cref="ToolException">The user declined, or the code ran out.</exception>
    public async Task<TimeSpan?> PollAsync(
        string clientId, DeviceCode code, IReadOnlyList<string> services, CancellationToken cancellationToken)
    {
        var (status, given) = await PostAsync(
            TokenAddress,
            new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                ["client_id"] = clientId,
                ["device_code"] = code.Code,
            },
            cancellationToken);
        if (status == HttpStatusCode.OK)
        {
            Keep(given, clientId, clientSecret: null, services);
            return null;
        }

        return Text(given, "error") switch
        {
            "authorization_pending" => code.Interval,
            "slow_down" => code.Interval + TimeSpan.FromSeconds(5),
            "authorization_declined" or "access_denied" => throw new ToolException("You declined on Microsoft's page."),
            "expired_token" => throw new ToolException("The code ran out. Start again."),
            _ => throw Refused(given),
        };
    }

    private static int Number(JsonElement given, string name, int otherwise) =>
        given.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) && number > 0 ? number : otherwise;
}
