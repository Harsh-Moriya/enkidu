using Enkidu.Contracts;
using Enkidu.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serilog.Core;

namespace Enkidu.Service;

/// <summary>The time zone the service keeps, which can be changed while it runs.</summary>
internal static class TimeZoneEndpoints
{
    public static TimeZoneSetting Of(ZonedTime time) => new(time.LocalTimeZone.Id, time.IsChosen, time.GetLocalNow());

    public static void MapTimeZone(this WebApplication app, EnkiduPaths paths, ZonedTime time, Logger logger) =>
        app.MapPut(ApiV1.TimeZone, IResult (SetTimeZoneRequest request) =>
        {
            var zone = request.TimeZone?.Trim();
            if (zone is not null && !TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _))
            {
                return Invalid($"There is no time zone called \"{zone}\". Give a name such as Europe/London or Asia/Kolkata.");
            }

            try
            {
                EnkiduConfig.SaveTimeZone(paths, zone);
            }
            catch (InvalidDataException exception)
            {
                return Invalid(exception.Message);
            }

            time.Choose(zone);
            logger.Information("The time zone is now {TimeZone}", time.LocalTimeZone.Id);
            return TypedResults.Ok(Of(time));
        });

    private static IResult Invalid(string detail) =>
        ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, detail);
}
