using Enkidu.Contracts;
using Enkidu.Core.Changes;
using Enkidu.Core.Team;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Enkidu.Service;

internal static class TeamEndpoints
{
    public static void MapTeam(this WebApplication app, TeamEditor editor)
    {
        Map(app, editor, TeamKind.Space, ApiV1.Spaces);
        Map(app, editor, TeamKind.Agent, ApiV1.Agents);
        Map(app, editor, TeamKind.Skill, ApiV1.Skills);
    }

    private static void Map(WebApplication app, TeamEditor editor, TeamKind kind, string route)
    {
        app.MapPost(route, (DefinitionChange request) => string.IsNullOrWhiteSpace(request.Name)
            ? ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, "name is required.")
            : Make(editor, team => team.Create(kind, request.Name, request), StatusCodes.Status201Created));
        app.MapPatch($"{route}/{{name}}", (string name, DefinitionChange request) => Make(editor, team => team.Edit(kind, name, request)));
        app.MapDelete($"{route}/{{name}}", (string name) => Make(editor, team => team.Remove(kind, name)));
        // A skill is read as its whole folder, which there is no route for.
        if (kind != TeamKind.Skill)
        {
            app.MapGet($"{route}/{{name}}", IResult (string name) => Answer(
                () => TypedResults.Json(editor.Read(kind, name), ContractsJsonContext.Default.DefinitionChange)));
        }
    }

    private static IResult Make(TeamEditor editor, Func<TeamEditor, HomePlan> plan, int status = StatusCodes.Status200OK) =>
        Result(() => editor.Make(plan), status);

    /// <summary>What was done as the response, or why it could not be done.</summary>
    internal static IResult Result(Func<string> change, int status = StatusCodes.Status200OK, string? refused = null) => Answer(
        () => TypedResults.Json(new DefinitionResult(change()), ContractsJsonContext.Default.DefinitionResult, statusCode: status), refused);

    internal static IResult Answer(Func<IResult> answer, string? refused = null)
    {
        try
        {
            return answer();
        }
        catch (TeamException exception)
        {
            var refusal = exception.Code switch
            {
                ErrorCodes.NotFound => StatusCodes.Status404NotFound,
                ErrorCodes.AlreadyExists => StatusCodes.Status409Conflict,
                var code when code == refused => StatusCodes.Status409Conflict,
                _ => StatusCodes.Status400BadRequest,
            };
            return ApiProblems.Result(refusal, exception.Code, exception.Message);
        }
    }
}
