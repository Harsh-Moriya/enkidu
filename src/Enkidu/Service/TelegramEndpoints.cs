using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Telegram;
using Enkidu.Core.Tools;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serilog.Core;

namespace Enkidu.Service;

/// <summary>The tokens and pairings of the two Telegram bots. A token goes in and never comes out.</summary>
internal static class TelegramEndpoints
{
    /// <param name="probe">Makes a client that uses the given token, to learn whether it works before it is kept.</param>
    public static void MapTelegram(
        this WebApplication app, TelegramBot bot, TelegramNotifier notifier, Secrets secrets, Func<string, TelegramApi> probe, Logger logger)
    {
        MapNotifications(app, notifier, secrets, probe, logger);

        // The code moves the bot to whoever sends it there, so the web app is told it only just after the passkey was used.
        app.MapGet(ApiV1.Telegram, (HttpContext context) =>
        {
            var status = bot.Status();
            return TypedResults.Ok(WebGate.LacksPasskey(context) ? status with { Pairing = null } : status);
        });

        app.MapPut(ApiV1.TelegramToken, async Task<IResult> (SetTelegramTokenRequest request, CancellationToken cancellationToken) =>
        {
            var (token, userName, refused) = await CheckedAsync(
                request, Secrets.TelegramTokenName, Secrets.TelegramNotifyTokenName, secrets, probe, cancellationToken);
            if (refused is not null)
            {
                return refused;
            }

            await bot.UseTokenAsync(token, userName);
            logger.Information("The Telegram bot token was set");
            return TypedResults.Ok(bot.Status());
        });

        app.MapPost(ApiV1.TelegramPairing, IResult () =>
        {
            if (bot.Status() is { Configured: false })
            {
                return ApiProblems.Result(
                    StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, "There is no bot token yet. Run `enkidu telegram setup` first.");
            }

            logger.Information("A Telegram pairing code was made");
            return TypedResults.Ok(bot.StartPairing());
        });

        app.MapDelete(ApiV1.Telegram, async Task<IResult> () =>
        {
            if (secrets.IsFromEnvironment(Secrets.TelegramTokenName))
            {
                return FromEnvironment(Secrets.TelegramTokenName);
            }

            await bot.RemoveAsync();
            logger.Information("The Telegram bot token and pairing were removed");
            return TypedResults.Ok(bot.Status());
        });
    }

    private static void MapNotifications(
        WebApplication app, TelegramNotifier notifier, Secrets secrets, Func<string, TelegramApi> probe, Logger logger)
    {
        // As for the chat bot, the code is told to the web app only just after the passkey was used.
        TelegramNotifyStatus Seen(HttpContext context, TelegramNotifyStatus status) =>
            WebGate.LacksPasskey(context) ? status with { Pairing = null } : status;

        app.MapGet(ApiV1.TelegramNotify, (HttpContext context) => TypedResults.Ok(Seen(context, notifier.Status())));

        app.MapPut(ApiV1.TelegramNotifyToken, async Task<IResult> (SetTelegramTokenRequest request, CancellationToken cancellationToken) =>
        {
            var (token, userName, refused) = await CheckedAsync(
                request, Secrets.TelegramNotifyTokenName, Secrets.TelegramTokenName, secrets, probe, cancellationToken);
            if (refused is not null)
            {
                return refused;
            }

            await notifier.UseTokenAsync(token, userName);
            logger.Information("The token of the Telegram bot that sends notifications was set");
            return TypedResults.Ok(notifier.Status());
        });

        app.MapPost(ApiV1.TelegramNotifyPairing, IResult () =>
        {
            if (notifier.Status() is { Configured: false })
            {
                return ApiProblems.Result(
                    StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, "There is no token yet for the bot that sends notifications.");
            }

            logger.Information("A pairing code was made for the Telegram bot that sends notifications");
            return TypedResults.Ok(notifier.StartPairing());
        });

        app.MapPatch(ApiV1.TelegramNotify, (HttpContext context, SetTelegramNotifyRequest request) =>
        {
            notifier.Choose(request.WhenAsked, request.Reports, request.Approvals);
            return TypedResults.Ok(Seen(context, notifier.Status()));
        });

        app.MapPost(ApiV1.TelegramNotifyTest, async Task<IResult> (HttpContext context, CancellationToken cancellationToken) =>
        {
            try
            {
                await notifier.SendAsync("A test message from Enkidu.", cancellationToken);
            }
            catch (ToolException exception)
            {
                return ApiProblems.Result(
                    notifier.Status().Paired ? StatusCodes.Status502BadGateway : StatusCodes.Status400BadRequest,
                    notifier.Status().Paired ? ErrorCodes.TelegramUnavailable : ErrorCodes.InvalidRequest,
                    exception.Message);
            }

            return TypedResults.Ok(Seen(context, notifier.Status()));
        });

        app.MapDelete(ApiV1.TelegramNotify, async Task<IResult> () =>
        {
            if (secrets.IsFromEnvironment(Secrets.TelegramNotifyTokenName))
            {
                return FromEnvironment(Secrets.TelegramNotifyTokenName);
            }

            await notifier.RemoveAsync();
            logger.Information("The token and pairing of the Telegram bot that sends notifications were removed");
            return TypedResults.Ok(notifier.Status());
        });
    }

    // The token to keep, once Telegram took it, or why it is not kept. The two bots must be two: what reads the chat bot's
    // messages would take the sending bot's too.
    private static async Task<(string Token, string UserName, IResult? Refused)> CheckedAsync(
        SetTelegramTokenRequest request, string name, string otherName, Secrets secrets, Func<string, TelegramApi> probe,
        CancellationToken cancellationToken)
    {
        (string, string, IResult?) Refuse(IResult result) => ("", "", result);
        if (secrets.IsFromEnvironment(name))
        {
            return Refuse(FromEnvironment(name));
        }

        var token = request.Token?.Trim() ?? "";
        // The number before the colon is the bot, whichever of its tokens this is.
        var same = secrets.Find(otherName) is { } other && other.Split(':')[0] == token.Split(':')[0]
            ? "That is the other bot's token. Make a second bot in BotFather for this."
            : null;
        if ((TelegramBot.TokenProblem(token) ?? same) is { } problem)
        {
            return Refuse(ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, problem));
        }

        try
        {
            return (token, await TelegramBot.CheckAsync(probe(token), cancellationToken), null);
        }
        catch (TelegramException exception) when (exception.IsRejectedToken)
        {
            return Refuse(ApiProblems.Result(
                StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, "Telegram does not accept that token. Copy it again from BotFather."));
        }
        catch (Exception exception) when (exception is TelegramException or HttpRequestException or TaskCanceledException)
        {
            // The reason may name the address, which holds the token.
            return Refuse(ApiProblems.Result(
                StatusCodes.Status502BadGateway, ErrorCodes.TelegramUnavailable, $"Telegram could not be reached: {secrets.Redact(exception.Message.Replace(token, "[secret removed]"))}"));
        }
    }

    private static IResult FromEnvironment(string name) => ApiProblems.Result(
        StatusCodes.Status409Conflict,
        ErrorCodes.KeyFromEnvironment,
        $"The bot token comes from the environment variable {name} of the service, which wins over secrets.env. "
        + "Change it where it is set, and restart the service.");
}
