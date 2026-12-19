using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Changes;
using Enkidu.Core.Knowledge;
using Enkidu.Core.Spaces;
using Enkidu.Core.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Enkidu.Service;

internal static class KnowledgeEndpoints
{
    public static void MapKnowledge(this WebApplication app, EnkiduPaths paths, KnowledgeEditor editor, TaskEditor tasks)
    {
        app.MapGet(ApiV1.Knowledge, IResult (Guid? spaceId) =>
        {
            if (Scan(paths, spaceId) is not { } scan)
            {
                return ApiProblems.UnknownSpace();
            }

            return TypedResults.Ok(new KnowledgeList([.. scan.Documents.Select(Describe)], scan.Problems));
        });

        app.MapGet(ApiV1.KnowledgeDocumentRoute, IResult (string path, Guid? spaceId) =>
        {
            if (Scan(paths, spaceId) is not { } scan)
            {
                return ApiProblems.UnknownSpace();
            }

            return scan.Documents.FirstOrDefault(document => document.Path == path) is { } found
                ? TypedResults.Ok(new KnowledgeText(Describe(found), found.Body))
                : ApiProblems.Result(StatusCodes.Status404NotFound, ErrorCodes.NotFound, $"There is no knowledge document {path}.");
        });

        app.MapPost(ApiV1.KnowledgeDocumentRoute, IResult (string path, Guid? spaceId, KnowledgeChange request) =>
            Change(paths, editor, spaceId, (knowledge, space) => knowledge.Add(space, path, request.Description ?? "", request.Text ?? ""), StatusCodes.Status201Created));

        app.MapPatch(ApiV1.KnowledgeDocumentRoute, IResult (string path, Guid? spaceId, KnowledgeChange request) =>
            Change(paths, editor, spaceId, (knowledge, space) => request.To switch
            {
                null => knowledge.Update(space, path, request.Description, request.Text),
                _ when request.Description is not null || request.Text is not null =>
                    throw new KnowledgeException(ErrorCodes.InvalidRequest, "Move on its own, and make other changes separately."),
                var to => knowledge.Move(space, path, to),
            }));

        app.MapDelete(ApiV1.KnowledgeDocumentRoute, IResult (string path, Guid? spaceId) =>
            Change(paths, editor, spaceId, (knowledge, space) => knowledge.Retire(space, path)));

        app.MapPost(ApiV1.KnowledgeLibrarian, IResult (Guid? spaceId) =>
        {
            var space = SpaceLibrary.Find(paths, spaceId);
            return spaceId is not null && space is null
                ? ApiProblems.UnknownSpace()
                : TeamEndpoints.Result(
                    () => tasks.Make(editor => editor.Create(KnowledgeLibrarian.NameIn(space?.Name), KnowledgeLibrarian.Change(space?.Name))),
                    StatusCodes.Status201Created);
        });
    }

    /// <summary>What was done as the response, or why it could not be done.</summary>
    private static IResult Change(
        EnkiduPaths paths, KnowledgeEditor editor, Guid? spaceId, Func<KnowledgeEditor, string?, HomePlan> plan, int status = StatusCodes.Status200OK)
    {
        var space = SpaceLibrary.Find(paths, spaceId);
        if (spaceId is not null && space is null)
        {
            return ApiProblems.UnknownSpace();
        }

        try
        {
            return TypedResults.Json(
                new DefinitionResult(editor.Make(knowledge => plan(knowledge, space?.Name))), ContractsJsonContext.Default.DefinitionResult, statusCode: status);
        }
        catch (KnowledgeException refused)
        {
            var refusal = refused.Code switch
            {
                ErrorCodes.NotFound => StatusCodes.Status404NotFound,
                ErrorCodes.AlreadyExists => StatusCodes.Status409Conflict,
                _ => StatusCodes.Status400BadRequest,
            };
            return ApiProblems.Result(refusal, refused.Code, refused.Message);
        }
    }

    // Null when the space asked for cannot be found.
    private static KnowledgeScan? Scan(EnkiduPaths paths, Guid? spaceId)
    {
        var space = SpaceLibrary.Find(paths, spaceId);
        return spaceId is not null && space is null ? null : KnowledgeLibrary.Scan(paths, space?.Name);
    }

    private static KnowledgeInfo Describe(KnowledgeDocument document) =>
        new(document.Path, document.Description, document.Updated, document.Body.Length, document.Oversized, document.Space);
}
