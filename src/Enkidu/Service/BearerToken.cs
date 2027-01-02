using System.Security.Cryptography;
using System.Text;
using Enkidu.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Enkidu.Service;

internal static class BearerToken
{
    /// <summary>
    /// Rejects every request without the token, including requests for paths that do not exist. The tool schemas are asked
    /// for by an extension's program with a token of its reply, which the API does not take, as the API's token does not open them.
    /// </summary>
    public static void RequireBearerToken(this WebApplication app, Func<string> currentToken, ToolSchemas schemas, WebGate? web)
    {
        app.Use(async (context, next) =>
        {
            // The web app's listener takes a passkey sign-in and never the token, and only it does.
            if (WebGate.IsWeb(context))
            {
                await web!.InvokeAsync(context, next);
                return;
            }

            var presented = ToolSchemaEndpoint.TokenOf(context.Request);
            if (presented is not null
                && (context.Request.Path.StartsWithSegments(ToolSchemas.EndpointPath)
                    ? schemas.Find(presented) is not null
                    // Digests share one length, so the comparison time reveals nothing about the token, not even its length.
                    : CryptographicOperations.FixedTimeEquals(Digest(presented), Digest(currentToken()))))
            {
                await next(context);
                return;
            }

            app.Logger.LogWarning("Rejected {Method} {Path}: missing or wrong token", context.Request.Method, context.Request.Path);
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.WWWAuthenticate = "Bearer";
        });
    }

    private static byte[] Digest(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
}
