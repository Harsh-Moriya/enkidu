using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Agents;
using Enkidu.Core.Spaces;
using Enkidu.Core.Tools;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Enkidu.Service;

internal static class SpaceEndpoints
{
    public static void MapSpaces(this WebApplication app, EnkiduPaths paths) =>
        app.MapGet(ApiV1.Spaces, () =>
        {
            var scan = SpaceLibrary.Scan(paths);
            return TypedResults.Ok(new SpaceList(
                [.. scan.Spaces.Select(space => new SpaceInfo(
                    space.Id,
                    space.Name,
                    space.Description,
                    space.Lead,
                    space.WorkingFolder,
                    space.Sandbox is { } mode ? SandboxModes.Name(mode) : null,
                    space.SandboxNetwork))],
                [.. scan.Problems, .. scan.Spaces.SelectMany(space => Faults(paths, space))]));
        });

    // What a usable space says that cannot be followed.
    private static IEnumerable<SpaceProblem> Faults(EnkiduPaths paths, SpaceDefinition space)
    {
        if (space.Lead is { } lead && AgentLibrary.Scan(paths, space.Name).Agents.All(agent => agent.Name != lead))
        {
            yield return new SpaceProblem(space.Name, $"The lead {lead} is not an agent, so the lead agent answers its chats.");
        }

        if (space.WorkingFolder is { } folder && !Directory.Exists(folder))
        {
            yield return new SpaceProblem(space.Name, $"The working_folder {folder} is not a folder on this computer.");
        }
    }
}
