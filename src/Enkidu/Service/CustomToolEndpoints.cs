using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.CustomTools;
using Enkidu.Core.Spaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Enkidu.Service;

internal static class CustomToolEndpoints
{
    /// <param name="builtIn">The names of Enkidu's own tools, which a custom tool cannot take.</param>
    public static void MapCustomTools(
        this WebApplication app, EnkiduPaths paths, IReadOnlyCollection<string> builtIn, TrustedTools trusted) =>
        app.MapGet(ApiV1.Tools, IResult (Guid? spaceId) =>
        {
            var space = SpaceLibrary.Find(paths, spaceId);
            if (spaceId is not null && space is null)
            {
                return ApiProblems.UnknownSpace();
            }

            // Inside a space, what a chat there is given; otherwise every tool there is, told apart by its space.
            var scan = space is null ? CustomToolLibrary.ScanAll(paths, builtIn) : CustomToolLibrary.Scan(paths, space.Name, builtIn);
            var problems = scan.Problems.Select(problem => new CustomToolProblem(problem.Folder, problem.Reason)).ToList();
            var items = new List<CustomToolInfo>();
            foreach (var tool in scan.Tools)
            {
                try
                {
                    var (folder, problem) = ToolFolder.Read(tool.Folder);
                    if (folder is null)
                    {
                        problems.Add(new CustomToolProblem(tool.Space is null ? tool.Name : $"{tool.Space}:{tool.Name}", problem!));
                        continue;
                    }

                    var asked = trusted.Find(tool.Space, tool.Name);
                    var state = TrustedTools.Covers(asked, folder.Hash, confined: true) ? ToolTrust.Trusted : asked is null ? ToolTrust.New : ToolTrust.Changed;
                    items.Add(new CustomToolInfo(tool.Name, tool.Description, tool.Space, state, tool.Secrets));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    problems.Add(new CustomToolProblem(tool.Name, $"The folder could not be read: {exception.Message}"));
                }
            }

            return TypedResults.Ok(new CustomToolList(items, problems));
        });
}
