using System.Text.Encodings.Web;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Accounts;
using Enkidu.Core.Mcp;
using Enkidu.Core.Spaces;
using Enkidu.Core.Tools;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serilog.Core;

namespace Enkidu.Service;

/// <summary>Signing in to other services, and out of them.</summary>
internal static class AccountEndpoints
{
    public static void MapAccounts(
        this WebApplication app,
        EnkiduPaths paths,
        AccountStore accounts,
        AccountSignIns signIns,
        GoogleSignIns google,
        McpServers servers,
        Secrets secrets,
        WebParts web,
        Logger logger)
    {
        McpServerDefinition? Server(string name, string? space) =>
            (space is null || SpaceLibrary.Scan(paths).Spaces.Any(one => one.Name == space))
                ? McpConfig.Scan(paths, space).Servers.FirstOrDefault(one => one.Name == name && one.Space == space && McpServers.MaySignIn(one))
                : null;

        // Every server at the address goes by the same sign-in.
        Task ChangedAsync(Uri address) => Task.WhenAll(McpConfig.ScanAll(paths).Servers
            .Where(server => server.Url == address)
            .Select(server => servers.SignInChangedAsync(server.Space, server.Name)));

        app.MapGet(ApiV1.Accounts, () => TypedResults.Ok(new AccountList(
        [
            .. McpConfig.ScanAll(paths).Servers
                .Where(McpServers.MaySignIn)
                .Select(server => (Server: server, Account: accounts.Find(server.Url!)))
                .Where(one => one.Account is not null)
                .Select(one => new AccountInfo(
                    one.Server.Name, one.Server.Space, one.Server.Url!.Host, one.Account!.Ended ? SignInStates.Ended : SignInStates.Connected)),
        ])));

        app.MapPost(ApiV1.McpSignInRoute, async Task<IResult> (string name, string? space) =>
        {
            if (Server(name, space) is not { } server)
            {
                return NoSuchServer();
            }

            if (web.Settings is not { } settings)
            {
                return Refused("Signing in comes back to the web app, which is not set up. Run `enkidu web on` first.");
            }

            logger.Information("The user signs in to the MCP server {Server} of space {Space}", name, space);
            try
            {
                var page = await signIns.StartAsync(server.Url!, new Uri(new Uri(settings.Url), ApiV1.SignInReturn));
                return TypedResults.Ok(new SignInStarted(page.AbsoluteUri));
            }
            catch (ToolException exception)
            {
                return Refused(secrets.Redact(exception.Message));
            }
        });

        app.MapDelete(ApiV1.McpSignInRoute, async Task<IResult> (string name, string? space) =>
        {
            if (Server(name, space) is not { } server)
            {
                return NoSuchServer();
            }

            accounts.Remove(server.Url!);
            await ChangedAsync(server.Url!);
            logger.Information("The user signed out of the MCP server {Server} of space {Space}", name, space);
            return TypedResults.NoContent();
        });

        if (web.Settings is null)
        {
            return;
        }

        // Open, as the browser may come back without the app's session: what it brings back is matched to what was asked.
        app.MapGet(ApiV1.SignInReturn, async Task<IResult> (HttpContext context, string? state, string? code, string? iss, string? error) =>
        {
            try
            {
                if (WebGate.IsWeb(context) && state is not null && await google.FinishAsync(state, code, error, context.RequestAborted))
                {
                    await ConnectedAccountEndpoints.EndServersAsync(servers, Google.Key);
                    logger.Information("A sign-in to Google was completed");
                    return Page(context, "Signed in to Google.", StatusCodes.Status200OK);
                }

                if (!WebGate.IsWeb(context) || state is null || await signIns.FinishAsync(state, code, iss, error) is not { } address)
                {
                    return Page(context, "This sign-in is over or was never begun. Start it again in Enkidu.", StatusCodes.Status400BadRequest);
                }

                await ChangedAsync(address);
                logger.Information("A sign-in to {Host} was completed", address.Host);
                return Page(context, $"Signed in to {address.Host}.", StatusCodes.Status200OK);
            }
            catch (ToolException exception)
            {
                logger.Warning("A sign-in could not be completed: {Reason}", secrets.Redact(exception.Message));
                return Page(context, secrets.Redact(exception.Message), StatusCodes.Status400BadRequest);
            }
        }).WithMetadata(OpenToAll.Instance);
    }

    // A page of its own, as the app may not be signed in where the browser comes back. What is said may quote the other
    // service, so all of it is written as text.
    private static IResult Page(HttpContext context, string said, int status)
    {
        context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; frame-ancestors 'none'";
        return Results.Content(
            $$"""
            <!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>Enkidu</title>
            <style>
              :root { color-scheme: light dark; }
              body { margin: 20vh auto 0; max-width: 22rem; padding: 0 1.25rem; text-align: center; font: 16px/1.5 system-ui, sans-serif;
                     background: light-dark(#f4f6f4, #0c0d0c); color: light-dark(#141815, #e9eeea); overflow-wrap: anywhere; }
              a { display: block; margin-top: 1.5rem; padding: .75rem; border-radius: 999px; font-weight: 600; text-decoration: none;
                  background: light-dark(#1f7a44, #2e9e5b); color: light-dark(#fff, #05140b); }
            </style>
            <body><p>{{HtmlEncoder.Default.Encode(said)}}</p><a href="/#/accounts">Back to Enkidu</a>
            """,
            "text/html; charset=utf-8",
            statusCode: status);
    }

    private static IResult NoSuchServer() =>
        ApiProblems.Result(StatusCodes.Status404NotFound, ErrorCodes.NotFound, "There is no such server that can be signed in to.");

    private static IResult Refused(string detail) =>
        ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, detail);
}
