using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Mcp;
using Enkidu.Core.Models;
using Enkidu.Core.Spaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Enkidu.Service;

internal static class McpEndpoints
{
    public static void MapMcp(this WebApplication app, EnkiduPaths paths, McpServers servers, Secrets secrets) =>
        app.MapGet(ApiV1.Mcp, IResult (Guid? spaceId) =>
        {
            var space = SpaceLibrary.Find(paths, spaceId);
            if (spaceId is not null && space is null)
            {
                return ApiProblems.UnknownSpace();
            }

            // Inside a space, what a chat there is given; otherwise every server there is, told apart by its space.
            var scan = space is null ? McpConfig.ScanAll(paths) : McpConfig.Scan(paths, space.Name);
            var items = scan.Servers.Select(server =>
            {
                var (state, error, tools) = servers.StateOf(server);
                return new McpServerInfo(
                    server.Name,
                    server.Description,
                    server.Space,
                    server.IsLocal ? McpKinds.Local : McpKinds.Remote,
                    state switch
                    {
                        McpState.Running => McpStates.Running,
                        McpState.Failed => McpStates.Failed,
                        _ => McpStates.NotStarted,
                    },
                    tools,
                    error is null ? null : secrets.Redact(error));
            });
            return TypedResults.Ok(new McpServerList(
                [.. items], [.. scan.Problems.Select(problem => new McpProblemInfo(problem.Source, problem.Reason))]));
        });
}
