using Enkidu.Contracts;
using Enkidu.Core.Changes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Enkidu.Service;

internal static class ChangeEndpoints
{
    private const int DefaultLimit = 50;

    private const int LargestLimit = 500;

    public static void MapChanges(this WebApplication app, ChangeLog changes)
    {
        app.MapGet(ApiV1.Changes, IResult (string? kind, Guid? spaceId, int? limit, Guid? before) =>
        {
            if (kind is not null && !ChangeKinds.All.Contains(kind))
            {
                return ApiProblems.Result(
                    StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, $"kind must be one of {string.Join(", ", ChangeKinds.All)}.");
            }

            if (limit is < 1 or > LargestLimit)
            {
                return ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, $"limit must be from 1 to {LargestLimit}.");
            }

            var most = limit ?? DefaultLimit;
            // One more than asked for says whether there are more.
            var found = changes.List(kind, spaceId, most + 1, before);
            return TypedResults.Ok(found.Count > most ? new ChangeList([.. found.Take(most)], found[most - 1].Id.ToString()) : new ChangeList(found));
        });

        app.MapGet(ApiV1.ChangeRoute, IResult (Guid id) =>
            changes.Find(id) is { } found
                ? TypedResults.Ok(found)
                : ApiProblems.Result(StatusCodes.Status404NotFound, ErrorCodes.NotFound, $"There is no change {id}."));

        app.MapPost(ApiV1.ChangeUndoRoute, IResult (Guid id) => TeamEndpoints.Result(
            () => changes.Undo(id), refused: ErrorCodes.UndoRefused));
    }
}
