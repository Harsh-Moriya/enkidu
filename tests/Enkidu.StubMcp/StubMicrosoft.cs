using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

// What stands in for Microsoft: its two sign-in addresses and what of Graph holds the mail and the calendar. GET /log says
// what it was asked. POST /approve and /decline answer for the user at the code, POST /short makes the tokens given from
// then on run out at once, and POST /revoke ends every sign-in. A token that renews the sign-in is good once.
internal static class StubMicrosoft
{
    public static void MapMicrosoft(this WebApplication app)
    {
        var log = new ConcurrentQueue<string>();
        var codes = new ConcurrentDictionary<string, (string Scope, string? Answer)>();
        var access = new ConcurrentDictionary<string, bool>();
        var renewal = new ConcurrentDictionary<string, string>();
        var lasts = 3600;

        static string Random() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        static IResult Refused(string error) =>
            Results.Json(new Dictionary<string, object> { ["error"] = error }, statusCode: StatusCodes.Status400BadRequest);

        app.MapPost("/consumers/oauth2/v2.0/devicecode", async (HttpRequest request) =>
        {
            var form = await request.ReadFormAsync();
            if (form["client_id"] == "stub-unknown")
            {
                return Refused("unauthorized_client");
            }

            var code = Random();
            codes[code] = (form["scope"].ToString(), null);
            log.Enqueue($"devicecode {form["client_id"]} {form["scope"]}");
            return Results.Json(new Dictionary<string, object>
            {
                ["device_code"] = code,
                ["user_code"] = "STUB-CODE",
                ["verification_uri"] = $"{request.Scheme}://{request.Host}/device",
                ["expires_in"] = 900,
                ["interval"] = 1,
            });
        });
        app.MapGet("/device", () => Results.Content("<p>Type the code.</p>", "text/html"));
        void Answer(string answer)
        {
            foreach (var (code, asked) in codes.ToArray())
            {
                codes[code] = (asked.Scope, answer);
            }
        }

        app.MapPost("/approve", () => Answer("yes"));
        app.MapPost("/decline", () => Answer("no"));
        app.MapPost("/consumers/oauth2/v2.0/token", async (HttpRequest request) =>
        {
            var form = await request.ReadFormAsync();
            var grant = form["grant_type"].ToString();
            string? scope = null;
            if (grant == "urn:ietf:params:oauth:grant-type:device_code" && codes.TryGetValue(form["device_code"].ToString(), out var asked))
            {
                if (asked.Answer != "yes")
                {
                    return Refused(asked.Answer is null ? "authorization_pending" : "authorization_declined");
                }

                codes.TryRemove(form["device_code"].ToString(), out _);
                scope = asked.Scope;
            }
            else if (grant == "refresh_token")
            {
                renewal.TryRemove(form["refresh_token"].ToString(), out scope);
            }

            log.Enqueue($"token {grant}{(form.ContainsKey("client_secret") ? " with a secret" : "")}{(scope is null ? " refused" : "")}");
            if (scope is null)
            {
                return Refused("invalid_grant");
            }

            var token = $"stub-access-{Random()}";
            var renew = $"stub-refresh-{Random()}";
            access[token] = true;
            renewal[renew] = scope;
            var who = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes("""{"preferred_username":"someone@outlook.com"}"""));
            return Results.Json(new Dictionary<string, object>
            {
                ["access_token"] = token,
                ["refresh_token"] = renew,
                ["expires_in"] = lasts,
                // As Microsoft gives them: without the address in front, and without offline_access.
                ["scope"] = string.Join(' ', scope.Split(' ').Where(one => one != "offline_access")),
                ["id_token"] = $"e30.{who}.sig",
            });
        });
        app.MapPost("/short", () => lasts = 1);
        app.MapPost("/revoke", () =>
        {
            access.Clear();
            renewal.Clear();
        });
        app.MapGet("/log", () => Results.Json(log.ToArray()));
        app.Map("/v1.0/{**path}", async (HttpContext context, string path) =>
        {
            var given = context.Request.Headers.Authorization.ToString();
            if (!(given.StartsWith("Bearer ", StringComparison.Ordinal) && access.ContainsKey(given[7..])))
            {
                return Results.StatusCode(StatusCodes.Status401Unauthorized);
            }

            using var reader = new StreamReader(context.Request.Body);
            var body = await reader.ReadToEndAsync();
            var method = context.Request.Method;
            log.Enqueue($"{method} /{path}{Uri.UnescapeDataString(context.Request.QueryString.Value ?? "")} {body}".TrimEnd());
            return (method, path) switch
            {
                ("GET", "me/messages") or ("GET", "me/mailFolders/inbox/messages") => Json($$"""{"value":[{{Message}}]}"""),
                ("GET", "me/messages/m1") => Json(Message),
                ("GET", "me/messages/missing") => Results.Json(
                    new Dictionary<string, object> { ["error"] = new Dictionary<string, string> { ["message"] = "The item was not found." } },
                    statusCode: StatusCodes.Status404NotFound),
                ("GET", "me/calendarView") => Json($$"""{"value":[{{Meeting}}]}"""),
                ("GET", "me/events/e1") => Json(Meeting),
                ("GET", "me/events/own") => Json("""{"id":"own","subject":"Gym","isOrganizer":true,"attendees":[],"start":{"dateTime":"2027-03-02T07:00:00"},"end":{"dateTime":"2027-03-02T08:00:00"}}"""),
                ("GET", "me/events/theirs") => Json(Meeting.Replace("\"isOrganizer\":true", "\"isOrganizer\":false", StringComparison.Ordinal)),
                ("POST", "me/messages") => Json("""{"id":"d1"}"""),
                ("POST", "me/messages/m1/createReply") => Json("""{"id":"d2"}"""),
                ("POST", "me/messages/m1/move") => Json("""{"id":"m2"}"""),
                ("POST", "me/events") => Json("""{"id":"e2"}"""),
                ("DELETE", _) => Results.NoContent(),
                ("PATCH", _) => Json("{}"),
                ("POST", _) => Results.Accepted(),
                _ => Results.NotFound(),
            };
        });
    }

    private const string Message = """
        {"id":"m1","subject":"Rent","from":{"emailAddress":{"name":"Landlord","address":"landlord@example.com"}},
         "toRecipients":[{"emailAddress":{"address":"someone@outlook.com"}},{"emailAddress":{"address":"flatmate@example.com"}}],
         "ccRecipients":[{"emailAddress":{"address":"agent@example.com"}}],
         "receivedDateTime":"2027-01-01T04:30:00Z","isRead":false,"bodyPreview":"Rent is due.","body":{"content":"Rent is due on Friday."}}
        """;

    private const string Meeting = """
        {"id":"e1","subject":"Viewing","isOrganizer":true,"isAllDay":false,"location":{"displayName":"The flat"},
         "organizer":{"emailAddress":{"address":"someone@outlook.com"}},
         "attendees":[{"emailAddress":{"address":"agent@example.com"}}],
         "start":{"dateTime":"2027-03-01T15:00:00.0000000"},"end":{"dateTime":"2027-03-01T16:00:00.0000000"}}
        """;

    private static IResult Json(string text) => Results.Content(text, "application/json");
}
