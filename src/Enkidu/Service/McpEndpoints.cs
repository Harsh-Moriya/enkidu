using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Accounts;
using Enkidu.Core.Mcp;
using Enkidu.Core.Models;
using Enkidu.Core.Spaces;
using Enkidu.Core.Tools;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serilog.Core;

namespace Enkidu.Service;

internal static class McpEndpoints
{
    public static void MapMcp(
        this WebApplication app,
        EnkiduPaths paths,
        McpServers servers,
        Secrets secrets,
        Sandbox sandbox,
        Action<ProgramRun> report,
        AccountStore accounts,
        Logger logger)
    {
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
                    server.Account is not null ? McpKinds.Account : server.IsLocal ? McpKinds.Local : McpKinds.Remote,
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

        SpaceDefinition? SpaceNamed(string name) => SpaceLibrary.Scan(paths).Spaces.FirstOrDefault(one => one.Name == name);

        bool IsPlace(string? space) => space is null || SpaceNamed(space) is not null;

        McpServerDetails Details(McpServerEntry entry, string name, string? space)
        {
            var server = McpConfig.Scan(paths, space).Servers.FirstOrDefault(one => one.Name == name && one.Space == space);
            var signIn = server is not null && McpServers.MaySignIn(server)
                ? accounts.Find(server.Url!) switch
                {
                    null => SignInStates.None,
                    { Ended: true } => SignInStates.Ended,
                    _ => SignInStates.Connected,
                }
                : null;
            return new(entry, SecretValues.States(secrets, McpConfig.SecretNames(entry)), signIn);
        }

        app.MapGet(ApiV1.McpServerRoute, IResult (string name, string? space) =>
        {
            if (!IsPlace(space))
            {
                return ApiProblems.UnknownSpace();
            }

            try
            {
                return McpConfig.Entry(paths, space, name) is { } entry ? TypedResults.Ok(Details(entry, name, space)) : NoSuchServer();
            }
            catch (InvalidDataException exception)
            {
                return Invalid(exception.Message);
            }
        });

        app.MapPut(ApiV1.McpServerRoute, IResult (string name, string? space, SaveMcpServerRequest request) =>
        {
            if (!IsPlace(space))
            {
                return ApiProblems.UnknownSpace();
            }

            if (request.Entry is not { } entry)
            {
                return Invalid("Give the server's entry.");
            }

            try
            {
                var problem = McpConfig.Problem(paths, space, name, entry)
                    ?? SecretValues.Problem(request.Secrets, McpConfig.SecretNames(entry));
                if (problem is not null)
                {
                    return Invalid(problem);
                }

                if (!McpConfig.Save(paths, space, name, entry, request.Create))
                {
                    return ApiProblems.Result(
                        StatusCodes.Status409Conflict, ErrorCodes.AlreadyExists, $"There is already a server named {name} there.");
                }

                SecretValues.Store(secrets, request.Secrets);
                logger.Information("The user saved the MCP server {Server} of space {Space}", name, space);
                return TypedResults.Ok(Details(McpConfig.Entry(paths, space, name)!, name, space));
            }
            catch (InvalidDataException exception)
            {
                return Invalid(exception.Message);
            }
        });

        app.MapDelete(ApiV1.McpServerRoute, async Task<IResult> (string name, string? space) =>
        {
            if (!IsPlace(space))
            {
                return ApiProblems.UnknownSpace();
            }

            try
            {
                if (!McpConfig.Remove(paths, space, name))
                {
                    return NoSuchServer();
                }
            }
            catch (InvalidDataException exception)
            {
                return Invalid(exception.Message);
            }

            await servers.EndAsync(space, name);
            logger.Information("The user removed the MCP server {Server} of space {Space}", name, space);
            return TypedResults.NoContent();
        });

        app.MapPost(ApiV1.McpTryRoute, async Task<IResult> (string name, string? space, CancellationToken cancellationToken) =>
        {
            if (!IsPlace(space))
            {
                return ApiProblems.UnknownSpace();
            }

            if (McpConfig.Scan(paths, space).Servers.FirstOrDefault(one => one.Name == name && one.Space == space) is not { } server)
            {
                return NoSuchServer();
            }

            logger.Information("The user tries the MCP server {Server} of space {Space}", name, space);
            // A copy of its own, ended at once: nothing a chat uses is started, and a chat still asks before it starts one.
            await using var once = new McpServers(secrets, sandbox, report, accounts: accounts);
            try
            {
                var mode = SandboxRule.ModeFor(sandbox.Settings, space is null ? null : SpaceNamed(space)?.Sandbox);
                var tools = await once.StartAsync(server, mode, cancellationToken);
                return TypedResults.Ok(new McpTryResult([.. tools.Select(tool => tool.Name)], null));
            }
            catch (ToolException exception)
            {
                return TypedResults.Ok(new McpTryResult([], secrets.Redact(exception.Message)));
            }
        });
    }

    private static IResult NoSuchServer() =>
        ApiProblems.Result(StatusCodes.Status404NotFound, ErrorCodes.NotFound, "There is no such MCP server.");

    private static IResult Invalid(string detail) =>
        ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, detail);
}
