using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;

// The sign-in a hosted MCP server has: it says where to sign in, registers who asks, sends the browser back with a code,
// and gives tokens for the code and for the token that renews them. The user is always taken to have agreed.
internal static class StubSignIn
{
    public static void MapSignIn(this WebApplication app)
    {
        // The challenge each code was asked with, and the tokens that still count.
        var codes = new ConcurrentDictionary<string, string>();
        var access = new ConcurrentDictionary<string, bool>();
        var renewal = new ConcurrentDictionary<string, bool>();

        static string Origin(HttpRequest request) => $"{request.Scheme}://{request.Host}";
        static string Random() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

        app.Use(async (context, next) =>
        {
            var given = context.Request.Headers.Authorization.ToString();
            if (context.Request.Path.StartsWithSegments("/mcp") && !(given.StartsWith("Bearer ", StringComparison.Ordinal) && access.ContainsKey(given[7..])))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.Headers.WWWAuthenticate =
                    $"Bearer resource_metadata=\"{Origin(context.Request)}/.well-known/oauth-protected-resource\"";
                return;
            }

            await next();
        });
        app.MapGet("/.well-known/oauth-protected-resource", (HttpRequest request) => Results.Json(new Dictionary<string, object>
        {
            ["resource"] = $"{Origin(request)}/mcp",
            ["authorization_servers"] = new[] { Origin(request) },
        }));
        app.MapGet("/.well-known/oauth-authorization-server", (HttpRequest request) => Results.Json(new Dictionary<string, object>
        {
            ["issuer"] = Origin(request),
            ["authorization_endpoint"] = $"{Origin(request)}/authorize",
            ["token_endpoint"] = $"{Origin(request)}/token",
            ["registration_endpoint"] = $"{Origin(request)}/register",
            ["response_types_supported"] = new[] { "code" },
            ["grant_types_supported"] = new[] { "authorization_code", "refresh_token" },
            ["code_challenge_methods_supported"] = new[] { "S256" },
            ["token_endpoint_auth_methods_supported"] = new[] { "none" },
        }));
        app.MapPost("/register", async (HttpRequest request) =>
        {
            var asked = await request.ReadFromJsonAsync<System.Text.Json.JsonElement>();
            return Results.Json(
                new Dictionary<string, object> { ["client_id"] = "stub-client", ["redirect_uris"] = asked.GetProperty("redirect_uris") },
                statusCode: StatusCodes.Status201Created);
        });
        app.MapGet("/authorize", (string redirect_uri, string state, string code_challenge) =>
        {
            var code = Random();
            codes[code] = code_challenge;
            return Results.Redirect(QueryHelpers.AddQueryString(redirect_uri, new Dictionary<string, string?> { ["code"] = code, ["state"] = state }));
        });
        app.MapPost("/token", async (HttpRequest request) =>
        {
            var form = await request.ReadFormAsync();
            var granted = form["grant_type"].ToString() switch
            {
                "authorization_code" => codes.TryRemove(form["code"].ToString(), out var challenge)
                    && challenge == WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"].ToString()))),
                "refresh_token" => renewal.TryRemove(form["refresh_token"].ToString(), out _),
                _ => false,
            };
            if (!granted)
            {
                return Results.Json(new Dictionary<string, object> { ["error"] = "invalid_grant" }, statusCode: StatusCodes.Status400BadRequest);
            }

            var token = $"stub-access-{Random()}";
            var renew = $"stub-refresh-{Random()}";
            access[token] = true;
            renewal[renew] = true;
            return Results.Json(new Dictionary<string, object>
            {
                ["access_token"] = token,
                ["refresh_token"] = renew,
                ["token_type"] = "Bearer",
                ["expires_in"] = 3600,
            });
        });
        app.MapPost("/revoke", () =>
        {
            access.Clear();
            renewal.Clear();
        });
    }
}
