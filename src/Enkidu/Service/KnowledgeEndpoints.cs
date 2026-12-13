using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Knowledge;
using Enkidu.Core.Spaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Enkidu.Service;

internal static class KnowledgeEndpoints
{
    public static void MapKnowledge(this WebApplication app, EnkiduPaths paths)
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
