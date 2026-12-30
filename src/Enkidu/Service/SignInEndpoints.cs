using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Enkidu.Contracts;
using Enkidu.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Core;

namespace Enkidu.Service;

/// <summary>Adding a device to the web app, signing it in and confirming that its user is still the one holding it.</summary>
internal static class SignInEndpoints
{
    public const string Confirm = "/auth/confirm";

    public const string ConfirmFinish = "/auth/confirm/finish";

    public const string ConfirmPassphrase = "/auth/confirm/passphrase";

    private const int LongestName = 40;

    public static void AddPasskeys(this IServiceCollection services, WebParts web)
    {
        PasskeyStore.AddTo(services, web);
        services.Configure<IdentityPasskeyOptions>(options =>
        {
            options.ServerDomain = web.Settings!.Domain;
            // The fingerprint or screen lock, not only a touch.
            options.UserVerificationRequirement = "required";
            options.ResidentKeyRequirement = "required";
            options.ValidateOrigin = context => ValueTask.FromResult(!context.CrossOrigin && context.Origin == web.Settings.Url);
        });
    }

    public static void MapSignIn(this WebApplication app, WebParts web, TimeProvider time, Logger logger)
    {
        if (web.Settings is null)
        {
            return;
        }

        var ceremonies = new Ceremonies(time);
        // Kept apart, so that neither can be answered as the other.
        var confirming = new Ceremonies(time);
        var passphrases = new Passphrases(time);
        var auth = app.MapGroup("/auth").WithMetadata(OpenToAll.Instance).AddEndpointFilter(OfTheApp);

        auth.MapPost("/pair", async Task<IResult> (PairRequest request, HttpContext context, IPasskeyHandler<Owner> passkeys) =>
        {
            if (!web.Pairing.IsValid(request.Code))
            {
                logger.Warning("A device gave a wrong or old pairing code");
                return WrongCode();
            }

            var options = await passkeys.MakeCreationOptionsAsync(Owner.Entity, context);
            var id = ceremonies.Add(new Ceremony(options.AttestationState!, request.Code, NameOf(request.Name)));
            return TypedResults.Ok(new PasskeyChallenge(id, JsonElement.Parse(options.CreationOptionsJson)));
        });

        auth.MapPost("/pair/finish", async Task<IResult> (PasskeyAnswer answer, HttpContext context, IPasskeyHandler<Owner> passkeys) =>
        {
            if (ceremonies.Take(answer.Ceremony) is not { Code: { } code } ceremony || answer.Credential.ValueKind != JsonValueKind.Object)
            {
                return TooLate();
            }

            var result = await passkeys.PerformAttestationAsync(new PasskeyAttestationContext
            {
                HttpContext = context, AttestationState = ceremony.State, CredentialJson = answer.Credential.GetRawText(),
            });
            if (!result.Succeeded)
            {
                logger.Warning("A new passkey was refused: {Reason}", result.Failure.Message);
                return Refused();
            }

            // Only now is the code used up, so that a fingerprint that was given up on does not cost it.
            if (!web.Pairing.Take(code))
            {
                return WrongCode();
            }

            var passkey = result.Passkey;
            var device = web.Store.Add(ceremony.Name!, new WebPasskey(
                passkey.CredentialId,
                passkey.PublicKey,
                passkey.SignCount,
                passkey.Transports,
                passkey.IsUserVerified,
                passkey.IsBackupEligible,
                passkey.IsBackedUp,
                passkey.AttestationObject,
                passkey.ClientDataJson,
                passkey.CreatedAt));
            logger.Information("The web device {DeviceId} was added", device.Id);
            WebGate.SetCookie(context, web.Store.StartSession(device.Id));
            return TypedResults.NoContent();
        });

        auth.MapPost("/signin", async Task<IResult> (HttpContext context, IPasskeyHandler<Owner> passkeys) =>
        {
            var options = await passkeys.MakeRequestOptionsAsync(null, context);
            var id = ceremonies.Add(new Ceremony(options.AssertionState!, Code: null, Name: null));
            return TypedResults.Ok(new PasskeyChallenge(id, JsonElement.Parse(options.RequestOptionsJson)));
        });

        auth.MapPost("/signin/finish", async Task<IResult> (PasskeyAnswer answer, HttpContext context, IPasskeyHandler<Owner> passkeys) =>
        {
            if (ceremonies.Take(answer.Ceremony) is not { Code: null } ceremony || answer.Credential.ValueKind != JsonValueKind.Object)
            {
                return TooLate();
            }

            var result = await passkeys.PerformAssertionAsync(new PasskeyAssertionContext
            {
                HttpContext = context, AssertionState = ceremony.State, CredentialJson = answer.Credential.GetRawText(),
            });
            if (!result.Succeeded || web.Store.DeviceOf(result.Passkey.CredentialId) is not { } device)
            {
                logger.Warning("A sign-in was refused: {Reason}", result.Failure?.Message ?? "the device was removed");
                return Refused();
            }

            web.Store.SignedIn(result.Passkey.CredentialId, result.Passkey.SignCount, result.Passkey.IsBackedUp);
            logger.Information("The web device {DeviceId} signed in", device.Id);
            WebGate.SetCookie(context, web.Store.StartSession(device.Id));
            return TypedResults.NoContent();
        });

        // The computer this browser was added as with a passphrase.
        WebPassphraseDevice? Computer(HttpContext context) =>
            context.Request.Cookies[WebGate.DeviceCookie] is { } key ? web.Store.DeviceWithKey(key) : null;

        // Null when the passphrase is right.
        IResult? Wrong(Guid device, string hash, string? typed)
        {
            var right = passphrases.Check(device, hash, typed);
            if (right == true)
            {
                return null;
            }

            logger.Warning("A passphrase was refused for the web device {DeviceId}: {Reason}", device, right is null ? "too many tries" : "wrong");
            return Problem(right is null
                ? "Too many wrong passphrases. Try again in 15 minutes."
                : "That is not the passphrase of this computer.");
        }

        auth.MapGet("/device", (HttpContext context) => TypedResults.Ok(new DeviceSignIn(Computer(context)?.Name)));

        auth.MapPost("/pair/passphrase", IResult (PassphrasePairRequest request, HttpContext context) =>
        {
            if (!web.Pairing.IsValid(request.Code))
            {
                logger.Warning("A device gave a wrong or old pairing code");
                return WrongCode();
            }

            if (Passphrases.Problem(request.Passphrase) is { } problem)
            {
                return Problem(problem);
            }

            var hash = Passphrases.Hash(request.Passphrase!);
            if (!web.Pairing.Take(request.Code))
            {
                return WrongCode();
            }

            var (device, key) = web.Store.AddWithPassphrase(NameOf(request.Name, "Computer"), hash);
            logger.Information("The web device {DeviceId} was added with a passphrase", device.Id);
            WebGate.SetDeviceCookie(context, key);
            WebGate.SetCookie(context, web.Store.StartSession(device.Id));
            return TypedResults.NoContent();
        });

        auth.MapPost("/passphrase", IResult (PassphraseRequest request, HttpContext context) =>
        {
            if (Computer(context) is not { } computer)
            {
                return Problem("This browser was not added with a passphrase. Add it with a code.");
            }

            if (Wrong(computer.DeviceId, computer.Hash, request.Passphrase) is { } refused)
            {
                return refused;
            }

            logger.Information("The web device {DeviceId} signed in with its passphrase", computer.DeviceId);
            WebGate.SetDeviceCookie(context, context.Request.Cookies[WebGate.DeviceCookie]!);
            WebGate.SetCookie(context, web.Store.StartSession(computer.DeviceId));
            return TypedResults.NoContent();
        });

        app.MapPost(ConfirmPassphrase, IResult (PassphraseRequest request, HttpContext context) =>
        {
            var device = WebGate.DeviceOf(context)!.Value;
            if (web.Store.PassphraseOf(device) is not { } hash)
            {
                return Problem("This device confirms with its passkey.");
            }

            if (Wrong(device, hash, request.Passphrase) is { } refused)
            {
                return refused;
            }

            web.Confirmed.Add(context.Request.Cookies[WebGate.Cookie]!);
            logger.Information("The web device {DeviceId} confirmed with its passphrase", device);
            return TypedResults.NoContent();
        }).AddEndpointFilter(OfTheApp);

        // These too are for a signed-in device only, which WebGate sees to.
        app.MapPost(Confirm, async Task<IResult> (HttpContext context, IPasskeyHandler<Owner> passkeys) =>
        {
            // Only the passkey of this device is offered, not one it may still hold from before.
            if (web.Store.PasskeyOf(WebGate.DeviceOf(context)!.Value) is not { } passkey)
            {
                return ApiProblems.Result(
                    StatusCodes.Status400BadRequest, ErrorCodes.PassphraseNeeded, "This device confirms with its passphrase.");
            }

            var options = await passkeys.MakeRequestOptionsAsync(null, context);
            var id = confirming.Add(new Ceremony(options.AssertionState!, Code: null, Name: null));
            var request = JsonNode.Parse(options.RequestOptionsJson)!;
            request["allowCredentials"] = new JsonArray(new JsonObject
            {
                ["type"] = "public-key",
                ["id"] = Base64Url.EncodeToString(passkey.CredentialId),
            });
            return TypedResults.Ok(new PasskeyChallenge(id, JsonElement.Parse(request.ToJsonString())));
        }).AddEndpointFilter(OfTheApp);

        app.MapPost(ConfirmFinish, async Task<IResult> (PasskeyAnswer answer, HttpContext context, IPasskeyHandler<Owner> passkeys) =>
        {
            if (confirming.Take(answer.Ceremony) is not { } ceremony || answer.Credential.ValueKind != JsonValueKind.Object)
            {
                return TooLate();
            }

            var result = await passkeys.PerformAssertionAsync(new PasskeyAssertionContext
            {
                HttpContext = context, AssertionState = ceremony.State, CredentialJson = answer.Credential.GetRawText(),
            });
            var device = WebGate.DeviceOf(context)!.Value;
            // Another device's passkey does not speak for this one.
            if (!result.Succeeded || web.Store.DeviceOf(result.Passkey.CredentialId)?.Id != device)
            {
                logger.Warning("A confirmation was refused: {Reason}", result.Failure?.Message ?? "the passkey is of another device");
                return Refused();
            }

            web.Store.SignedIn(result.Passkey.CredentialId, result.Passkey.SignCount, result.Passkey.IsBackedUp);
            web.Confirmed.Add(context.Request.Cookies[WebGate.Cookie]!);
            logger.Information("The web device {DeviceId} confirmed with its passkey", device);
            return TypedResults.NoContent();
        }).AddEndpointFilter(OfTheApp);

        auth.MapPost("/signout", (HttpContext context) =>
        {
            // Another tab of the browser must not go on being shown the chat.
            if (context.Request.Cookies[WebGate.Cookie] is { } token && web.Store.EndSession(token) is { } device)
            {
                web.Open.Abort(device);
            }

            WebGate.DeleteCookie(context);
            return TypedResults.NoContent();
        });
    }

    // Signing in belongs to the app's listener, with all that stands before it there.
    private static async ValueTask<object?> OfTheApp(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        WebGate.IsWeb(context.HttpContext) ? await next(context) : TypedResults.NotFound();

    private static string NameOf(string? given, string otherwise = "Phone")
    {
        var name = new string([.. (given ?? "").Where(letter => !char.IsControl(letter))]).Trim();
        return name.Length == 0 ? otherwise : name.Length > LongestName ? name[..LongestName].Trim() : name;
    }

    private static IResult WrongCode() => Problem("That code is not valid. Run `enkidu web pair` on the server for a new one.");

    private static IResult TooLate() => Problem("That took too long. Try again.");

    private static IResult Refused() => Problem("The passkey was not accepted.");

    private static IResult Problem(string detail) =>
        ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, detail);

    /// <param name="State">What the framework needs to check the answer.</param>
    /// <param name="Code">The pairing code, for adding a device; null for signing in.</param>
    private sealed record Ceremony(string State, string? Code, string? Name);

    // The attempts in progress. Anyone can start one, so they are few and short-lived.
    private sealed class Ceremonies(TimeProvider time)
    {
        private const int Most = 100;

        private static readonly TimeSpan Life = TimeSpan.FromMinutes(5);

        private readonly ConcurrentDictionary<string, (Ceremony Ceremony, DateTimeOffset Ends)> _open = new();

        public string Add(Ceremony ceremony)
        {
            var now = time.GetUtcNow();
            foreach (var (old, entry) in _open)
            {
                if (now >= entry.Ends)
                {
                    _open.TryRemove(old, out _);
                }
            }

            while (_open.Count >= Most)
            {
                _open.TryRemove(_open.MinBy(entry => entry.Value.Ends).Key, out _);
            }

            var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            _open[id] = (ceremony, now + Life);
            return id;
        }

        // Each is answered once.
        public Ceremony? Take(string? id) =>
            id is not null && _open.TryRemove(id, out var entry) && time.GetUtcNow() < entry.Ends ? entry.Ceremony : null;
    }
}
