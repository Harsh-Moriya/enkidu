using Enkidu.Contracts;
using Enkidu.Core.Accounts;
using Enkidu.Core.Mcp;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serilog.Core;

namespace Enkidu.Service;

/// <summary>Connecting the Google account, choosing what of it agents may use, and disconnecting it.</summary>
internal static class GoogleEndpoints
{
    public static void MapGoogle(
        this WebApplication app, Google google, GoogleSignIns signIns, McpServers servers, WebParts web, Logger logger)
    {
        Uri? Back() => web.Settings is { } settings ? new Uri(new Uri(settings.Url), ApiV1.SignInReturn) : null;

        GoogleAccountInfo Info()
        {
            var account = google.Account;
            return new GoogleAccountInfo(
                account is null ? SignInStates.None : account.Ended ? SignInStates.Ended : SignInStates.Connected,
                account?.Who,
                account?.Tokens.ClientId,
                Back()?.AbsoluteUri,
                [
                    .. GoogleService.All.Select(service => new GoogleServiceInfo(
                        service.Id,
                        service.Title,
                        account?.Services?.Contains(service.Id) == true,
                        Google.Granted(account?.Tokens.Scope, service),
                        account?.Used?.TryGetValue(service.Id, out var used) == true ? used : null)),
                ]);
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

            var services = GoogleService.All.Where(service => request.Services?.Contains(service.Id) == true).ToList();
            if (services.Count == 0)
            {
                return Refused("Choose at least one of Gmail, Drive and Calendar.");
            }

            logger.Information("The user signs in to Google");
            return TypedResults.Ok(new SignInStarted(signIns.Start(clientId, secret, services, back).AbsoluteUri));
        });

        app.MapPut(ApiV1.GoogleServices, async Task<IResult> (GoogleSwitches request) =>
        {
            if (google.Account is not { } account)
            {
                return ApiProblems.Result(StatusCodes.Status404NotFound, ErrorCodes.NotFound, "Google is not signed in to.");
            }

            var wanted = request.Services ?? [];
            if (GoogleService.All.FirstOrDefault(service => wanted.Contains(service.Id) && !Google.Granted(account.Tokens.Scope, service)) is { } missing)
            {
                return Refused($"The sign-in has no rights for {missing.Title}. Sign in again with it switched on.");
            }

            google.Switch(wanted);
            await EndServersAsync(servers);
            logger.Information("Of the Google account, agents may use {Services}", wanted);
            return TypedResults.Ok(Info());
        });

        app.MapDelete(ApiV1.GoogleAccount, async (CancellationToken cancellationToken) =>
        {
            await google.SignOutAsync(cancellationToken);
            await EndServersAsync(servers);
            logger.Information("The user signed out of Google");
            return TypedResults.NoContent();
        });
    }

    /// <summary>Ends the running servers of the account, so that their next use goes by the sign-in as it is now.</summary>
    public static Task EndServersAsync(McpServers servers) =>
        Task.WhenAll(GoogleService.All.Select(service => servers.SignInChangedAsync(space: null, service.Server)));

    private static IResult Refused(string detail) =>
        ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, detail);
}
