using Enkidu.Contracts;
using Enkidu.Core.Removal;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serilog.Core;

namespace Enkidu.Service;

internal static class RemovedEndpoints
{
    public static void MapRemoved(this WebApplication app, RemovedBin bin, Logger logger)
    {
        app.MapGet(ApiV1.Removed, () => new RemovedList(bin.List()));

        app.MapGet(ApiV1.RemovedPreviewRoute, IResult (string path) => TeamEndpoints.Answer(
            () => TypedResults.Json(new RemovedPreview(bin.Preview(path)), ContractsJsonContext.Default.RemovedPreview)));

        app.MapPost(ApiV1.RemovedRestoreRoute, IResult (RestoreRemovedRequest request, HttpContext context) =>
        {
            // A tool can act on the computer, so putting one back takes the passkey, as installing one does.
            if (WebGate.LacksPasskey(context) && bin.List().Any(entry => entry.Path == request.Path && entry.Kind == RemovedKinds.Tool))
            {
                return WebGate.AsksPasskey();
            }

            return TeamEndpoints.Result(
                () =>
                {
                    var done = bin.Restore(request.Path);
                    logger.Information("The user restored what was removed");
                    return done;
                },
                refused: ErrorCodes.UndoRefused);
        });

        app.MapDelete(ApiV1.Removed, IResult (string? path, bool? all, string? kind) =>
        {
            if (path is null == (all is not true))
            {
                return ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, "Give a path, or all=true.");
            }

            return TeamEndpoints.Result(() =>
            {
                var done = path is null ? bin.DeleteAll(kind) : bin.Delete(path);
                logger.Information("The user deleted what was removed, for good");
                return done;
            });
        });
    }
}
