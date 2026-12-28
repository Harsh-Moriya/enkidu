using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Telegram;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serilog.Core;

namespace Enkidu.Service;

/// <summary>The Telegram bot's token and pairing. The token goes in and never comes out.</summary>
internal static class TelegramEndpoints
{
    /// <param name="probe">Makes a client that uses the given token, to learn whether it works before it is kept.</param>
    public static void MapTelegram(
        this WebApplication app, TelegramBot bot, Secrets secrets, Func<string, TelegramApi> probe, Logger logger)
    {
        // The code moves the bot to whoever sends it there, so the web app is told it only just after the passkey was used.
        app.MapGet(ApiV1.Telegram, (HttpContext context) =>
        {
            var status = bot.Status();
            return TypedResults.Ok(WebGate.LacksPasskey(context) ? status with { Pairing = null } : status);
        });

        app.MapPut(ApiV1.TelegramToken, async Task<IResult> (SetTelegramTokenRequest request, CancellationToken cancellationToken) =>
        {
            if (secrets.IsFromEnvironment(Secrets.TelegramTokenName))
            {
                return FromEnvironment();
            }

            var token = request.Token?.Trim() ?? "";
            if (TelegramBot.TokenProblem(token) is { } problem)
            {
                return ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, problem);
            }

            string userName;
            try
            {
                userName = await TelegramBot.CheckAsync(probe(token), cancellationToken);
            }
            catch (TelegramException exception) when (exception.IsRejectedToken)
            {
                return ApiProblems.Result(
                    StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, "Telegram does not accept that token. Copy it again from BotFather.");
            }
            catch (Exception exception) when (exception is TelegramException or HttpRequestException or TaskCanceledException)
            {
                // The reason may name the address, which holds the token.
                return ApiProblems.Result(
                    StatusCodes.Status502BadGateway, ErrorCodes.TelegramUnavailable, $"Telegram could not be reached: {secrets.Redact(exception.Message.Replace(token, "[secret removed]"))}");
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
                return FromEnvironment();
            }

            await bot.RemoveAsync();
            logger.Information("The Telegram bot token and pairing were removed");
            return TypedResults.Ok(bot.Status());
        });
    }

    private static IResult FromEnvironment() => ApiProblems.Result(
        StatusCodes.Status409Conflict,
        ErrorCodes.KeyFromEnvironment,
        $"The bot token comes from the environment variable {Secrets.TelegramTokenName} of the service, which wins over secrets.env. "
        + "Change it where it is set, and restart the service.");
}
