using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Learning;
using Enkidu.Core.Spaces;
using Enkidu.Core.Tasks;
using Enkidu.Core.Team;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Enkidu.Service;

internal static class SuggestionEndpoints
{
    public static void MapSuggestions(this WebApplication app, Suggestions suggestions, EnkiduPaths paths, TaskEditor tasks)
    {
        app.MapPost(ApiV1.LearningReview, IResult (Guid? spaceId) =>
        {
            var space = SpaceLibrary.Find(paths, spaceId);
            return spaceId is not null && space is null
                ? ApiProblems.UnknownSpace()
                : TeamEndpoints.Result(
                    () => tasks.Make(editor => editor.Create(LearningReview.NameIn(space?.Name), LearningReview.Change(space?.Name))),
                    StatusCodes.Status201Created);
        });

        app.MapGet(ApiV1.Suggestions, IResult (string? status, Guid? spaceId) =>
            status is not null && !SuggestionStatuses.All.Contains(status)
                ? ApiProblems.Result(
                    StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, $"status must be one of {string.Join(", ", SuggestionStatuses.All)}.")
                : TypedResults.Ok(new SuggestionList(suggestions.List(status ?? SuggestionStatuses.Waiting, spaceId))));

        app.MapPatch(ApiV1.SuggestionRoute, IResult (Guid id, EditSuggestionRequest request) =>
            Answer(() => TypedResults.Json(suggestions.Edit(id, request.Text, request.Description), ContractsJsonContext.Default.SuggestionInfo)));

        app.MapPost(ApiV1.SuggestionApproveRoute, IResult (Guid id, ApproveSuggestionRequest request) =>
            Answer(() => Result(suggestions.Approve(id, request.Shown))));

        app.MapPost(ApiV1.SuggestionRejectRoute, IResult (Guid id, RejectSuggestionRequest? request) =>
            Answer(() =>
            {
                suggestions.Reject(id, request?.Note);
                return Result("Rejected the suggestion. It will not be suggested again.");
            }));
    }

    private static IResult Result(string message) => TypedResults.Json(new DefinitionResult(message), ContractsJsonContext.Default.DefinitionResult);

    private static IResult Answer(Func<IResult> answer)
    {
        try
        {
            return answer();
        }
        catch (TeamException exception)
        {
            var status = exception.Code switch
            {
                ErrorCodes.NotFound => StatusCodes.Status404NotFound,
                ErrorCodes.AlreadyExists or ErrorCodes.SuggestionChanged or ErrorCodes.SuggestionDecided => StatusCodes.Status409Conflict,
                _ => StatusCodes.Status400BadRequest,
            };
            return ApiProblems.Result(status, exception.Code, exception.Message);
        }
    }
}
