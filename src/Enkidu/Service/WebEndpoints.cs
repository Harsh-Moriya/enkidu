using System.Net;
using System.Net.Sockets;
using Enkidu.Contracts;
using Enkidu.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serilog.Core;

namespace Enkidu.Service;

/// <summary>Managing the web app from the API: where it is served, the devices that sign in and the code that adds one.</summary>
internal static class WebEndpoints
{
    public static void MapWeb(this WebApplication app, EnkiduPaths paths, WebParts web, Logger logger)
    {
        app.MapGet(ApiV1.Web, (HttpContext context) => TypedResults.Ok(State(web, EnkiduConfig.Load(paths).Web, WebGate.DeviceOf(context))));

        app.MapPut(ApiV1.Web, IResult (SetWebRequest request) =>
        {
            var config = EnkiduConfig.Load(paths);
            var domain = request.Domain?.Trim().ToLowerInvariant() ?? "";
            if (!WebSettings.IsDomain(domain))
            {
                return Invalid($"`{request.Domain}` is not a host name. Give the name alone, such as app.example.com, or localhost.");
            }

            var port = request.Port ?? config.Web?.Port ?? WebSettings.DefaultPort;
            if (port is < 1 or > 65535 || port == config.ServicePort)
            {
                return Invalid($"The port must be between 1 and 65535 and not {config.ServicePort}, which the service listens on.");
            }

            // A port another program holds would stop the service from starting again.
            if (port != web.Settings?.Port && !IsFree(port))
            {
                return Invalid($"Another program listens on port {port}. Choose another with --port.");
            }

            var saved = new WebSettings(domain, port);
            EnkiduConfig.SaveWeb(paths, saved);
            logger.Information("The web app was set to be served at {Url} on port {Port}", saved.Url, saved.Port);
            return TypedResults.Ok(State(web, saved));
        });

        app.MapDelete(ApiV1.Web, () =>
        {
            EnkiduConfig.SaveWeb(paths, null);
            logger.Information("The web app was turned off");
            return TypedResults.Ok(State(web, null));
        });

        app.MapDelete(ApiV1.WebDevices, IResult (string name) =>
        {
            if (web.Store.Remove(name) is not { } device)
            {
                return ApiProblems.Result(StatusCodes.Status404NotFound, ErrorCodes.NotFound, $"There is no device named `{name}`.");
            }

            web.Open.End(device.Id);
            logger.Information("The web device {DeviceId} was removed", device.Id);
            return TypedResults.NoContent();
        });

        app.MapPost(ApiV1.WebPairing, IResult () =>
        {
            // The code is for the listener that is running, not for settings saved since it started.
            if (web.Settings is not { } settings)
            {
                return ApiProblems.Result(
                    StatusCodes.Status409Conflict, ErrorCodes.InvalidRequest, "The web app is off. Turn it on with: enkidu web on <domain>");
            }

            var (code, expiresAt) = web.Pairing.Make();
            logger.Information("A web pairing code was made");
            return TypedResults.Ok(new WebPairingCode(code, expiresAt, settings.Url));
        });
    }

    private static WebState State(WebParts web, WebSettings? settings, Guid? asking = null) => new(
        settings?.Url,
        settings?.Port,
        [.. web.Store.Devices().Select(device => new WebDeviceInfo(device.Name, device.AddedAt, device.LastUsedAt, device.Id == asking))]);

    private static bool IsFree(int port)
    {
        try
        {
            using var socket = new TcpListener(IPAddress.Loopback, port);
            socket.Start();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static IResult Invalid(string detail) =>
        ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, detail);
}
