using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Enkidu.Service;

internal static class BearerToken
{
    private const string Scheme = "Bearer ";

    /// <summary>Rejects every request without the token, including requests for paths that do not exist.</summary>
    public static void RequireBearerToken(this WebApplication app, string token)
    {
        var expected = Digest(token);
        app.Use(async (context, next) =>
        {
            if (context.Request.Headers.Authorization is [{ } header]
                && header.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase)
                // Digests share one length, so the comparison time reveals nothing about the token, not even its length.
                && CryptographicOperations.FixedTimeEquals(Digest(header[Scheme.Length..]), expected))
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
