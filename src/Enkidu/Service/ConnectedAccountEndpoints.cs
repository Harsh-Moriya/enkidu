using Enkidu.Contracts;
using Enkidu.Core.Accounts;
using Enkidu.Core.Mcp;
using Enkidu.Core.Tools;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serilog.Core;

namespace Enkidu.Service;

/// <summary>Connecting the Google and Microsoft accounts, choosing what of them agents may use, and disconnecting them.</summary>
internal static class ConnectedAccountEndpoints
{
    public static void MapGoogle(
        this WebApplication app, Google google, GoogleSignIns signIns, McpServers servers, WebParts web, Logger logger)
    {
        Uri? Back() => web.Settings is { } settings ? new Uri(new Uri(settings.Url), ApiV1.SignInReturn) : null;

        GoogleAccountInfo Info()
        {
            var account = google.Account;
            return new GoogleAccountInfo(
                State(account), account?.Who, account?.Tokens.ClientId, Back()?.AbsoluteUri, Parts(account, Google.Key));
        }

        app.MapGet(ApiV1.GoogleAccount, () => TypedResults.Ok(Info()));

        app.MapPost(ApiV1.GoogleSignIn, IResult (GoogleSignInRequest request) =>
        {
            if (Back() is not { } back)
            {
                return Refused("Signing in comes back to the web app, which is not set up. Run `enkidu web on` first.");
            }

            var stored = google.Account?.Tokens;
            var clientId = request.ClientId?.Trim() is { Length: > 0 } typed ? typed : stored?.ClientId;
            // A secret is kept only for the client it belongs to.
            var secret = request.ClientSecret?.Trim() is { Length: > 0 } given ? given : clientId == stored?.ClientId ? stored?.ClientSecret : null;
            if (clientId is null || secret is null)
            {
                return Refused("Give the client ID and the client secret of the client you made.");
            }

            var services = AccountService.Of(Google.Key).Where(service => request.Services?.Contains(service.Id) == true).ToList();
            if (services.Count == 0)
            {
                return Refused("Choose at least one of Gmail, Drive and Calendar.");
            }

            logger.Information("The user signs in to Google");
            return TypedResults.Ok(new SignInStarted(signIns.Start(clientId, secret, services, back).AbsoluteUri));
        });

        app.MapSwitches(ApiV1.GoogleServices, google, Google.Key, "Google", Info, servers, logger);

        app.MapDelete(ApiV1.GoogleAccount, async (CancellationToken cancellationToken) =>
        {
            await google.SignOutAsync(cancellationToken);
            await EndServersAsync(servers, Google.Key);
            logger.Information("The user signed out of Google");
            return TypedResults.NoContent();
        });
    }

    public static void MapMicrosoft(
        this WebApplication app, MicrosoftAccount microsoft, MicrosoftSignIns signIns, McpServers servers, Logger logger)
    {
        MicrosoftAccountInfo Info()
        {
            var account = microsoft.Account;
            return new MicrosoftAccountInfo(
                State(account), account?.Who, account?.Tokens.ClientId, Shown(signIns.Waiting), signIns.Failed,
                Parts(account, MicrosoftAccount.Key));
        }

        app.MapGet(ApiV1.MicrosoftAccount, () => TypedResults.Ok(Info()));

        app.MapPost(ApiV1.MicrosoftSignIn, async Task<IResult> (MicrosoftSignInRequest request, CancellationToken cancellationToken) =>
        {
            var clientId = request.ClientId?.Trim() is { Length: > 0 } typed ? typed : microsoft.Account?.Tokens.ClientId;
            if (clientId is null)
            {
                return Refused("Give the Application (client) ID of the application you registered.");
            }

            var services = AccountService.Of(MicrosoftAccount.Key).Where(service => request.Services?.Contains(service.Id) == true)
                .Select(service => service.Id).ToList();
            if (services.Count == 0)
            {
                return Refused("Choose at least one of mail, calendar and files.");
            }

            logger.Information("The user signs in to Microsoft");
            try
            {
                return TypedResults.Ok(Shown(await signIns.StartAsync(clientId, services, cancellationToken)));
            }
            catch (ToolException exception)
            {
                return Refused(exception.Message);
            }
        });

        app.MapSwitches(ApiV1.MicrosoftServices, microsoft, MicrosoftAccount.Key, "Microsoft", Info, servers, logger);

        app.MapDelete(ApiV1.MicrosoftAccount, async (CancellationToken cancellationToken) =>
        {
            // First, so that a sign-in that completes as this is asked does not bring the account back.
            await signIns.CancelAsync();
            await microsoft.SignOutAsync(cancellationToken);
            await EndServersAsync(servers, MicrosoftAccount.Key);
            logger.Information("The user signed out of Microsoft");
            return TypedResults.NoContent();
        });
    }

    /// <summary>Ends the running servers of an account, so that their next use goes by the sign-in as it is now.</summary>
    public static Task EndServersAsync(McpServers servers, string account) =>
        Task.WhenAll(AccountService.Of(account).Select(service => servers.SignInChangedAsync(space: null, service.Server)));

    private static void MapSwitches<TInfo>(
        this WebApplication app, string address, OAuthAccount signedIn, string key, string title, Func<TInfo> info,
        McpServers servers, Logger logger) =>
        app.MapPut(address, async Task<IResult> (AccountSwitches request) =>
        {
            if (signedIn.Account is not { } account)
            {
                return ApiProblems.Result(StatusCodes.Status404NotFound, ErrorCodes.NotFound, $"{title} is not signed in to.");
            }

            var wanted = request.Services ?? [];
            if (AccountService.Of(key).FirstOrDefault(service => wanted.Contains(service.Id) && !service.GrantedBy(account.Tokens.Scope)) is { } missing)
            {
                return Refused($"The sign-in has no rights for {missing.Title}. Sign in again with it switched on.");
            }

            signedIn.Switch(wanted);
            await EndServersAsync(servers, key);
            logger.Information("Of the {Account} account, agents may use {Services}", title, wanted);
            return TypedResults.Ok(info());
        });

    private static string State(Account? account) =>
        account is null ? SignInStates.None : account.Ended ? SignInStates.Ended : SignInStates.Connected;

    private static IReadOnlyList<AccountServiceInfo> Parts(Account? account, string key) =>
    [
        .. AccountService.Of(key).Select(service => new AccountServiceInfo(
            service.Id,
            service.Title,
            account?.Services?.Contains(service.Id) == true,
            service.GrantedBy(account?.Tokens.Scope),
            account?.Used?.TryGetValue(service.Id, out var used) == true ? used : null)),
    ];

    private static MicrosoftCode? Shown(DeviceCode? code) => code is null ? null : new MicrosoftCode(code.UserCode, code.Page.AbsoluteUri, code.Until);

    private static IResult Refused(string detail) =>
        ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, detail);
}
