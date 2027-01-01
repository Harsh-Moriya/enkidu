using Enkidu.Contracts;
using Enkidu.Core.Files;
using Enkidu.Core.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Enkidu.Service;

internal static class FileEndpoints
{
    public static void MapFiles(this WebApplication app, FileCatalog catalog, SentFiles sent)
    {
        app.MapGet(ApiV1.Files, IResult (Guid? spaceId, Guid? taskId, Guid? runId, Guid? conversationId, string? state, Guid? sentTo, bool? noSpace, bool? byTask, int? limit, string? before) =>
            Paging.Refuse(limit, before, out var place) ?? Answer(() =>
            {
                var filter = new FileFilter(spaceId, taskId, runId, conversationId, state, sentTo, noSpace ?? false, byTask ?? false);
                if (limit is not { } most)
                {
                    return TypedResults.Ok(new AgentFileList(catalog.List(filter, before: place)));
                }

                var found = catalog.List(filter, most + 1, place);
                return TypedResults.Ok(new AgentFileList(
                    [.. found.Take(most)],
                    found.Count > most ? new ListPlace(found[most - 1].UpdatedAt, found[most - 1].Id).ToString() : null,
                    place is null ? catalog.Count(filter) : null));
            }));

        app.MapGet(ApiV1.FileRoute, IResult (Guid id) =>
            catalog.Get(id) is { } file ? TypedResults.Ok(file) : ApiProblems.Result(StatusCodes.Status404NotFound, ErrorCodes.NotFound, $"There is no file with the id {id}."));

        app.MapGet(ApiV1.FileContentRoute, IResult (Guid id, HttpContext context) =>
            Answer(() =>
            {
                var content = catalog.Content(id);
                return Download(context, content.FullPath, content.MediaType, content.Name);
            }));

        app.MapGet(ApiV1.SentRoute, IResult (Guid id, HttpContext context) =>
            sent.Find(id) is { } file
                ? Download(context, file.FullPath, file.MediaType, file.Name)
                : ApiProblems.Result(StatusCodes.Status404NotFound, ErrorCodes.NotFound, $"There is no sent file with the id {id}."));

        app.MapPatch(ApiV1.FileRoute, IResult (Guid id, AgentFileChange request) => Answer(() => TypedResults.Ok(catalog.Change(id, request))));

        app.MapDelete(ApiV1.FileRoute, IResult (Guid id) => Answer(() => TypedResults.Ok(catalog.Remove(id))));
    }

    private static IResult Download(HttpContext context, string path, string mediaType, string name)
    {
        // A page or script in a file must not run with the service's origin when a browser opens it.
        context.Response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'; style-src 'unsafe-inline'; img-src data:";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        return TypedResults.PhysicalFile(path, mediaType, name);
    }

    private static IResult Answer(Func<IResult> action)
    {
        try
        {
            return action();
        }
        catch (FileCatalogException refused)
        {
            var status = refused.Code switch
            {
                ErrorCodes.NotFound => StatusCodes.Status404NotFound,
                ErrorCodes.AlreadyExists => StatusCodes.Status409Conflict,
                _ => StatusCodes.Status400BadRequest,
            };
            return ApiProblems.Result(status, refused.Code, refused.Message);
        }
    }
}
