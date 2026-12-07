using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Skills;
using Enkidu.Core.Spaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Enkidu.Service;

internal static class SkillEndpoints
{
    public static void MapSkills(this WebApplication app, EnkiduPaths paths) =>
        app.MapGet(ApiV1.Skills, IResult (Guid? spaceId) =>
        {
            var space = SpaceLibrary.Find(paths, spaceId);
            if (spaceId is not null && space is null)
            {
                return ApiProblems.UnknownSpace();
            }

            var scan = SkillLibrary.Scan(paths, space?.Name);
            return TypedResults.Ok(new SkillList(
                [.. scan.Skills.Select(skill => new SkillInfo(skill.Name, skill.Description, skill.Space))], scan.Problems));
        });
}
