using Enkidu.Contracts;
using Enkidu.Core.Files;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Enkidu.Service;

internal static class FileEndpoints
{
    public static void MapFiles(this WebApplication app, FileCatalog catalog)
    {
        app.MapGet(ApiV1.Files, IResult (Guid? spaceId, Guid? taskId, Guid? runId, Guid? conversationId, string? state) =>
            Answer(() => TypedResults.Ok(new AgentFileList(catalog.List(new FileFilter(spaceId, taskId, runId, conversationId, state))))));

        app.MapGet(ApiV1.FileRoute, IResult (Guid id) =>
            catalog.Get(id) is { } file ? TypedResults.Ok(file) : ApiProblems.Result(StatusCodes.Status404NotFound, ErrorCodes.NotFound, $"There is no file with the id {id}."));

        app.MapGet(ApiV1.FileContentRoute, IResult (Guid id, HttpContext context) =>
            Answer(() =>
            {
                var content = catalog.Content(id);
                // A page or script in a file must not run with the service's origin when a browser opens it.
                context.Response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'; style-src 'unsafe-inline'; img-src data:";
                context.Response.Headers.XContentTypeOptions = "nosniff";
                return TypedResults.PhysicalFile(content.FullPath, content.MediaType, content.Name);
            }));

        app.MapPatch(ApiV1.FileRoute, IResult (Guid id, AgentFileChange request) => Answer(() => TypedResults.Ok(catalog.Change(id, request))));

        app.MapDelete(ApiV1.FileRoute, IResult (Guid id) => Answer(() => TypedResults.Ok(catalog.Remove(id))));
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
