using Enkidu.Contracts;
using Enkidu.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serilog.Core;

namespace Enkidu.Service;

/// <summary>The settings that are not of models or time, and those shown that only the server can change.</summary>
internal static class SettingsEndpoints
{
    public static void MapSettings(this WebApplication app, EnkiduPaths paths, EnkiduConfig config, LiveLimits limits, int port, Logger logger)
    {
        ServiceSettings Now() => new(
            limits.DailyCapUsd, limits.ChatFolder, Path.Combine(paths.FilesDirectory, "chat"), port, config.ClaudePath);

        IResult Save(Action save)
        {
            try
            {
                save();
            }
            catch (InvalidDataException exception)
            {
                return Invalid(exception.Message);
            }

            logger.Information("The daily limit is now {DailyCapUsd} and the chat folder {ChatFolder}", limits.DailyCapUsd, limits.ChatFolder);
            return TypedResults.Ok(Now());
        }

        app.MapGet(ApiV1.Settings, Now);
        app.MapPut(ApiV1.DailyCap, IResult (SetDailyCapRequest request) =>
            request.Usd is <= 0
                ? Invalid("The daily limit must be more than 0, or none.")
                : Save(() => limits.SaveDailyCap(request.Usd)));
        app.MapPut(ApiV1.ChatFolder, IResult (SetChatFolderRequest request) =>
        {
            var folder = request.Path?.Trim();
            if (string.IsNullOrEmpty(folder))
            {
                return Save(() => limits.SaveChatFolder(null));
            }

            if (!Path.IsPathFullyQualified(folder))
            {
                return Invalid("Give the folder's full path.");
            }

            return Directory.Exists(folder)
                ? Save(() => limits.SaveChatFolder(folder))
                : Invalid($"{folder} is not a folder on this computer.");
        });
    }

    private static IResult Invalid(string detail) =>
        ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, detail);
}
