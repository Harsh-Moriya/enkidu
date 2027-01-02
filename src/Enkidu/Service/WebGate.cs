using System.Collections.Concurrent;
using System.Threading.RateLimiting;
using Enkidu.Contracts;
using Enkidu.Core;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Serilog.Core;

namespace Enkidu.Service;

/// <summary>What the parts of the web app share.</summary>
/// <param name="Settings">Where it is served; null while it is off.</param>
internal sealed record WebParts(WebSettings? Settings, WebStore Store, PairingCodes Pairing, Confirmations Confirmed)
{
    public OpenRequests Open { get; } = new();

    /// <summary>
    /// The chats written to since the service started, and whether the last message came from the app, whose replies are
    /// then announced. No turn outlives the service, so it is not stored.
    /// </summary>
    public ConcurrentDictionary<Guid, bool> FromApp { get; } = new();
}

/// <summary>
/// The requests each device has going, so that removing it or signing it out ends its streams and not only its later requests.
/// </summary>
internal sealed class OpenRequests
{
    private readonly Lock _lock = new();
    private readonly Dictionary<HttpContext, Guid> _going = [];
    private readonly HashSet<Guid> _removed = [];

    /// <returns>False when the device was removed while its session was being looked up.</returns>
    public bool TryAdd(Guid device, HttpContext context)
    {
        lock (_lock)
        {
            if (_removed.Contains(device))
            {
                return false;
            }

            _going.Add(context, device);
            return true;
        }
    }

    public void Remove(HttpContext context)
    {
        lock (_lock)
        {
            _going.Remove(context);
        }
    }

    /// <summary>Ends what the device has going, and takes nothing more from it: it was removed.</summary>
    public void End(Guid device)
    {
        lock (_lock)
        {
            _removed.Add(device);
            Abort(device);
        }
    }

    /// <summary>Ends what the device has going. A stream whose session still holds is opened again by the browser.</summary>
    public void Abort(Guid device)
    {
        lock (_lock)
        {
            foreach (var (context, _) in _going.Where(entry => entry.Value == device))
            {
                context.Abort();
            }
        }
    }
}

/// <summary>Marks an endpoint of the web app's listener as open to anyone, which is only what signing in takes.</summary>
internal sealed class OpenToAll
{
    public static readonly OpenToAll Instance = new();
}

/// <summary>
/// What stands before every request on the web app's listener, which the internet reaches through what serves HTTPS.
/// Nothing answers without a session but the app's own files and signing in, and a signed-in device reaches only the routes
/// listed here: a route added elsewhere is closed to it until it is listed.
/// What could keep a stolen session in, or take everything away, is listed apart and takes the passkey again.
/// </summary>
internal sealed class WebGate(WebSettings settings, WebStore store, OpenRequests open, Confirmations confirmed, Logger logger) : IDisposable
{
    public const string Cookie = "__Host-enkidu";

    /// <summary>What a computer that signs in with a passphrase keeps, without which the passphrase is not taken.</summary>
    public const string DeviceCookie = "__Host-enkidu-device";

    // The longest a browser keeps a cookie. Each sign-in with the passphrase starts it again.
    private static readonly TimeSpan DeviceLife = TimeSpan.FromDays(400);

    private const string Listener = "enkidu.web";

    // Under which a signed-in request notes its device.
    private static readonly object DeviceKey = new();

    private static readonly object PasskeyKey = new();

    // Signing in sends little; the API's own limit is for images.
    private const int MostSignInBody = 64 * 1024;

    private static readonly HashSet<(string Method, string Route)> SignedIn =
    [
        ("GET", ApiV1.Status),
        ("GET", ApiV1.Conversations),
        ("POST", ApiV1.Conversations),
        ("GET", ApiV1.ConversationRoute),
        ("PATCH", ApiV1.ConversationRoute),
        ("DELETE", ApiV1.ConversationRoute),
        ("GET", ApiV1.ExportRoute),
        ("POST", ApiV1.CompactRoute),
        ("GET", ApiV1.Models),
        ("GET", ApiV1.ImageModels),
        ("GET", ApiV1.SpeechModels),
        ("POST", ApiV1.Speech),
        ("GET", ApiV1.Skills),
        ("GET", ApiV1.Knowledge),
        ("GET", ApiV1.KnowledgeDocumentRoute),
        ("POST", ApiV1.KnowledgeDocumentRoute),
        ("PATCH", ApiV1.KnowledgeDocumentRoute),
        ("DELETE", ApiV1.KnowledgeDocumentRoute),
        ("POST", ApiV1.KnowledgeLibrarian),
        ("GET", ApiV1.Tools),
        ("GET", ApiV1.Mcp),
        ("GET", ApiV1.McpServerRoute),
        ("GET", ApiV1.Accounts),
        ("GET", ApiV1.GoogleAccount),
        ("GET", ApiV1.MicrosoftAccount),
        ("GET", ApiV1.ToolRoute),
        ("GET", ApiV1.ToolDrafts),
        ("DELETE", ApiV1.ToolDrafts),
        ("GET", ApiV1.ToolDraftFiles),
        ("GET", ApiV1.Suggestions),
        ("PATCH", ApiV1.SuggestionRoute),
        ("POST", ApiV1.SuggestionApproveRoute),
        ("POST", ApiV1.SuggestionRejectRoute),
        ("POST", ApiV1.LearningReview),
        ("GET", ApiV1.Removed),
        ("GET", ApiV1.RemovedPreviewRoute),
        ("POST", ApiV1.RemovedRestoreRoute),
        ("DELETE", ApiV1.Removed),
        ("POST", ApiV1.RemovedDeleteRoute),
        ("GET", ApiV1.Changes),
        ("GET", ApiV1.ChangeRoute),
        ("POST", ApiV1.ChangeUndoRoute),
        ("POST", ApiV1.MessagesRoute),
        ("POST", ApiV1.UploadRoute),
        ("GET", ApiV1.EventsRoute),
        ("POST", ApiV1.CancelTurnRoute),
        ("POST", ApiV1.ApprovalRoute),
        ("GET", ApiV1.ImageRoute),
        ("GET", ApiV1.SentRoute),
        ("GET", ApiV1.Files),
        ("GET", ApiV1.FileContentRoute),
        ("GET", ApiV1.FileRoute),
        ("PATCH", ApiV1.FileRoute),
        ("DELETE", ApiV1.FileRoute),
        ("GET", ApiV1.Approvals),
        ("GET", ApiV1.Notices),
        ("GET", ApiV1.Agents),
        ("POST", ApiV1.Agents),
        ("GET", ApiV1.Agents + "/{name}"),
        ("PATCH", ApiV1.Agents + "/{name}"),
        ("DELETE", ApiV1.Agents + "/{name}"),
        ("GET", ApiV1.Spaces),
        ("POST", ApiV1.Spaces),
        ("GET", ApiV1.Spaces + "/{name}"),
        ("PATCH", ApiV1.Spaces + "/{name}"),
        ("DELETE", ApiV1.Spaces + "/{name}"),
        ("GET", ApiV1.Tasks),
        ("POST", ApiV1.Tasks),
        ("PATCH", ApiV1.Tasks + "/{name}"),
        ("DELETE", ApiV1.Tasks + "/{name}"),
        ("POST", ApiV1.Tasks + "/{name}/release"),
        ("POST", ApiV1.Tasks + "/{name}/hold"),
        ("POST", ApiV1.Tasks + "/{name}/run"),
        ("POST", ApiV1.ReleaseAllTasks),
        ("GET", ApiV1.Tasks + "/{name}/runs"),
        ("GET", ApiV1.Runs),
        ("GET", ApiV1.Web),
        ("DELETE", ApiV1.WebDevices),
        ("GET", ApiV1.WebPush),
        ("PUT", ApiV1.WebPush),
        ("DELETE", ApiV1.WebPush),
        ("GET", ApiV1.Providers),
        ("GET", ApiV1.Vault),
        ("GET", ApiV1.Telegram),
        ("GET", ApiV1.TelegramNotify),
        ("PATCH", ApiV1.TelegramNotify),
        ("POST", ApiV1.TelegramNotifyTest),
        ("GET", ApiV1.Usage),
        ("PUT", ApiV1.TimeZone),
        ("GET", ApiV1.ModelSettings),
        ("PATCH", ApiV1.ModelSettings),
        ("GET", ApiV1.Extensions),
        ("GET", ApiV1.Settings),
        ("PUT", ApiV1.ChatFolder),
        ("GET", ApiV1.Memory),
        ("GET", ApiV1.MemoryFile),
        ("PUT", ApiV1.MemoryFile),
        ("GET", ApiV1.Permissions),
        ("POST", SignInEndpoints.Confirm),
        ("POST", SignInEndpoints.ConfirmFinish),
        ("POST", SignInEndpoints.ConfirmPassphrase),
    ];

    private static readonly HashSet<(string Method, string Route)> PasskeyAgain =
    [
        ("PUT", ApiV1.ProviderKeyRoute),
        ("DELETE", ApiV1.ProviderKeyRoute),
        ("PUT", ApiV1.VaultEntryRoute),
        ("DELETE", ApiV1.VaultEntryRoute),
        ("PUT", ApiV1.TelegramToken),
        ("POST", ApiV1.TelegramPairing),
        ("DELETE", ApiV1.Telegram),
        ("PUT", ApiV1.TelegramNotifyToken),
        ("POST", ApiV1.TelegramNotifyPairing),
        ("DELETE", ApiV1.TelegramNotify),
        ("GET", ApiV1.Backup),
        ("PUT", ApiV1.DailyCap),
        ("PUT", ApiV1.Permissions),
        ("PUT", ApiV1.McpServerRoute),
        ("DELETE", ApiV1.McpServerRoute),
        ("POST", ApiV1.McpTryRoute),
        ("POST", ApiV1.McpSignInRoute),
        ("DELETE", ApiV1.McpSignInRoute),
        ("POST", ApiV1.GoogleSignIn),
        ("PUT", ApiV1.GoogleServices),
        ("DELETE", ApiV1.GoogleAccount),
        ("POST", ApiV1.MicrosoftSignIn),
        ("PUT", ApiV1.MicrosoftServices),
        ("DELETE", ApiV1.MicrosoftAccount),
        ("PUT", ApiV1.ToolRoute),
        ("DELETE", ApiV1.ToolRoute),
        ("POST", ApiV1.ToolInstall),
    ];

    private readonly PartitionedRateLimiter<string> _attempts = PartitionedRateLimiter.Create<string, string>(
        client => RateLimitPartition.GetFixedWindowLimiter(
            client, _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));

    public static void Mark(ListenOptions listen) => listen.Use(next => connection =>
    {
        connection.Items[Listener] = true;
        return next(connection);
    });

    /// <summary>Whether the request came to the web app's listener.</summary>
    public static bool IsWeb(HttpContext context) =>
        context.Features.Get<IConnectionItemsFeature>()?.Items.ContainsKey(Listener) == true;

    /// <summary>The signed-in device the request came from; null for one that came to the API's listener.</summary>
    public static Guid? DeviceOf(HttpContext context) => context.Items.TryGetValue(DeviceKey, out var device) ? (Guid?)device : null;

    /// <summary>Whether the request is of the web app and its device has not used its passkey a short while ago.</summary>
    public static bool LacksPasskey(HttpContext context) => IsWeb(context) && !context.Items.ContainsKey(PasskeyKey);

    /// <summary>The answer to what takes the passkey, which the web app then asks its user for.</summary>
    public static IResult AsksPasskey() => ApiProblems.Result(
        StatusCodes.Status403Forbidden, ErrorCodes.PasskeyNeeded, "Confirm it is you with this device's passkey or passphrase.");

    public static void SetCookie(HttpContext context, string token) => context.Response.Cookies.Append(Cookie, token, Options(WebStore.SessionLife));

    public static void SetDeviceCookie(HttpContext context, string key) => context.Response.Cookies.Append(DeviceCookie, key, Options(DeviceLife));

    public static void DeleteCookie(HttpContext context) => context.Response.Cookies.Delete(Cookie, Options(null));

    private static CookieOptions Options(TimeSpan? life) =>
        new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = life, IsEssential = true };

    public void Dispose() => _attempts.Dispose();

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var request = context.Request;
        var headers = context.Response.Headers;
        // Nothing from elsewhere is loaded, so that text a model wrote cannot make the device ask another server for anything.
        headers.ContentSecurityPolicy =
            "default-src 'self'; img-src 'self' data: blob:; object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";
        if (!settings.IsLocal)
        {
            headers.StrictTransportSecurity = "max-age=31536000";
        }

        // A name that only happens to lead here, as in DNS rebinding, is not answered.
        if (!string.Equals(request.Host.Value, settings.Host, StringComparison.OrdinalIgnoreCase))
        {
            Refuse(context, StatusCodes.Status421MisdirectedRequest, "another host was named");
            return;
        }

        if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method) && request.Headers.Origin != settings.Url)
        {
            Refuse(context, StatusCodes.Status403Forbidden, "it did not come from the app's own address");
            return;
        }

        var endpoint = context.GetEndpoint();
        if (endpoint?.Metadata.GetMetadata<OpenToAll>() is not null)
        {
            using var lease = _attempts.AttemptAcquire(ClientOf(context));
            if (!lease.IsAcquired)
            {
                Refuse(context, StatusCodes.Status429TooManyRequests, "too many attempts");
                return;
            }

            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } body)
            {
                body.MaxRequestBodySize = MostSignInBody;
            }

            headers.CacheControl = "no-store";
            await next(context);
            return;
        }

        if (endpoint is null)
        {
            await WebFiles.ServeAsync(context);
            return;
        }

        var asked = endpoint is RouteEndpoint route ? (request.Method, route.RoutePattern.RawText!) : default;
        var again = PasskeyAgain.Contains(asked);
        if (!again && !SignedIn.Contains(asked))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (request.Cookies[Cookie] is not { } token || store.UseSession(token) is not { } session)
        {
            Refuse(context, StatusCodes.Status401Unauthorized, "not signed in");
            return;
        }

        if (session.Extended)
        {
            SetCookie(context, token);
        }

        headers.CacheControl = "no-store";
        if (confirmed.Holds(token))
        {
            context.Items[PasskeyKey] = true;
        }
        else if (again)
        {
            logger.Information("{Method} {Path} waits for the passkey of the web device {DeviceId}", request.Method, request.Path.Value, session.DeviceId);
            await AsksPasskey().ExecuteAsync(context);
            return;
        }

        if (!open.TryAdd(session.DeviceId, context))
        {
            Refuse(context, StatusCodes.Status401Unauthorized, "not signed in");
            return;
        }

        context.Items[DeviceKey] = session.DeviceId;
        try
        {
            await next(context);
        }
        finally
        {
            open.Remove(context);
        }
    }

    // What serves HTTPS adds the address it was reached from at the end; what a client wrote itself comes before it.
    private static string ClientOf(HttpContext context) =>
        context.Request.Headers["X-Forwarded-For"].ToString().Split(',')[^1].Trim() is { Length: > 0 } forwarded
            ? forwarded
            : context.Connection.RemoteIpAddress?.ToString() ?? "";

    private void Refuse(HttpContext context, int status, string reason)
    {
        logger.Warning(
            "Refused {Method} {Path} from {Client}: {Reason}", context.Request.Method, context.Request.Path.Value, ClientOf(context), reason);
        context.Response.StatusCode = status;
    }
}
