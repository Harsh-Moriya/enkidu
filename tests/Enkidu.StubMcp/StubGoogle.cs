using System.Collections.Concurrent;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

// What stands in for Google: its sign-in page, its token address and one MCP server at the address of each part of the
// account. GET /log says what it was asked. POST /short makes the tokens given from then on run out at once, and
// POST /revoke ends every sign-in.
internal static class StubGoogle
{
    public static readonly ConcurrentQueue<string> Log = new();

    public static void MapGoogle(this WebApplication app)
    {
        var codes = new ConcurrentDictionary<string, (string Challenge, string Scope)>();
        var access = new ConcurrentDictionary<string, bool>();
        var renewal = new ConcurrentDictionary<string, string>();
        var lasts = 3600;

        static string Random() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

        app.Use(async (context, next) =>
        {
            var path = context.Request.Path.Value ?? "";
            var given = context.Request.Headers.Authorization.ToString();
            if (path.EndsWith("/mcp/v1", StringComparison.Ordinal)
                && !(given.StartsWith("Bearer ", StringComparison.Ordinal) && access.ContainsKey(given[7..])))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            await next();
        });
        app.MapGet("/o/oauth2/v2/auth", (string client_id, string redirect_uri, string state, string scope, string code_challenge, string access_type) =>
        {
            var code = Random();
            var given = client_id == "stub-without-drive" ? string.Join(' ', scope.Split(' ').Where(one => !one.Contains("/drive", StringComparison.Ordinal))) : scope;
            codes[code] = (code_challenge, given);
            Log.Enqueue($"page {client_id} {access_type}");
            return Results.Redirect(QueryHelpers.AddQueryString(redirect_uri, new Dictionary<string, string?> { ["code"] = code, ["state"] = state }));
        });
        app.MapPost("/token", async (HttpRequest request) =>
        {
            var form = await request.ReadFormAsync();
            var grant = form["grant_type"].ToString();
            Log.Enqueue($"token {grant}");
            string? scope = null;
            if (form["client_secret"] == "stub-secret")
            {
                if (grant == "authorization_code" && codes.TryRemove(form["code"].ToString(), out var asked)
                    && asked.Challenge == WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"].ToString()))))
                {
                    scope = asked.Scope;
                }
                else if (grant == "refresh_token")
                {
                    renewal.TryGetValue(form["refresh_token"].ToString(), out scope);
                }
            }

            if (scope is null)
            {
                return Results.Json(new Dictionary<string, object> { ["error"] = "invalid_grant" }, statusCode: StatusCodes.Status400BadRequest);
            }

            var token = $"stub-access-{Random()}";
            access[token] = true;
            var answer = new Dictionary<string, object> { ["access_token"] = token, ["expires_in"] = lasts, ["scope"] = scope };
            if (grant == "authorization_code")
            {
                var renew = $"stub-refresh-{Random()}";
                renewal[renew] = scope;
                answer["refresh_token"] = renew;
                var who = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes("""{"email":"someone@example.com"}"""));
                answer["id_token"] = $"e30.{who}.sig";
            }

            return Results.Json(answer);
        });
        app.MapPost("/short", () => lasts = 1);
        app.MapPost("/revoke", () =>
        {
            Log.Enqueue("revoke");
            access.Clear();
            renewal.Clear();
        });
        app.MapGet("/log", () => Results.Json(Log.ToArray()));
        foreach (var part in new[] { "gmail", "drive", "calendar" })
        {
            app.MapMcp($"/{part}/mcp/v1");
        }
    }
}

// The tools of each part are the same: one that only reads, one that sends and so is confirmed, and one Google's
// documents do not name.
[McpServerToolType]
internal sealed class StubGoogleTools
{
    [McpServerTool(Name = "search_threads"), Description("Finds mail.")]
    public static string Search([Description("What to look for.")] string query) => $"one thread about {query}";

    [McpServerTool(Name = "mystery"), Description("Something new.")]
    public static string Mystery() => "done";

    [McpServerTool(Name = "send_message"), Description("Sends a mail.")]
    public static string Send(RequestContext<CallToolRequestParams> context, string to, string subject)
    {
        if (context.Params?.InputResponses is { } responses && responses.TryGetValue("approval_choice", out var response))
        {
            var answer = response.Deserialize(InputResponse.ElicitResultJsonTypeInfo);
            var choice = answer?.Content?.TryGetValue("approval_choice", out var value) == true ? value.GetString() : answer?.Action;
            StubGoogle.Log.Enqueue($"answered {choice}");
            return choice == "ALLOW_ONCE" ? $"sent to {to}" : "not sent: the user denied it";
        }

        throw new InputRequiredException(
            new Dictionary<string, InputRequest>
            {
                ["approval_choice"] = InputRequest.ForElicitation(new ElicitRequestParams
                {
                    Message = $"Send \"{subject}\" to {to}?",
                    RequestedSchema = new ElicitRequestParams.RequestSchema
                    {
                        Properties =
                        {
                            ["approval_choice"] = new ElicitRequestParams.UntitledSingleSelectEnumSchema
                            {
                                Enum = ["ALLOW_ONCE", "DENY_ONCE", "ALLOW_TOOL_ALWAYS"],
                            },
                        },
                        Required = ["approval_choice"],
                    },
                }),
            },
            requestState: "asked");
    }
}
