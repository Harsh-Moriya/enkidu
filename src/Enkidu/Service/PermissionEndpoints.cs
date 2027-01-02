using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Agents;
using Enkidu.Core.Diagnosis;
using Enkidu.Core.Mcp;
using Enkidu.Core.Spaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serilog.Core;

namespace Enkidu.Service;

/// <summary>The rules of one policy file, read and changed a tool at a time.</summary>
internal static class PermissionEndpoints
{
    /// <param name="toolNames">The tools there are now, the user's own included.</param>
    public static void MapPermissions(
        this WebApplication app, EnkiduPaths paths, IReadOnlyCollection<string> toolNames, McpServers mcp, Logger logger)
    {
        // Only a file of a space or an agent that is there is read or written: no path comes from the client.
        string? FileOf(string? space, string? agent)
        {
            if (agent is not null)
            {
                return AgentLibrary.ScanAll(paths).Agents.Any(one => one.Name == agent && one.Space == space)
                    ? paths.AgentPolicyFile(agent, space)
                    : null;
            }

            if (space is not null)
            {
                return SpaceLibrary.Scan(paths).Spaces.Any(one => one.Name == space) ? paths.SpacePolicyFile(space) : null;
            }

            return paths.PolicyFile;
        }

        // The tools there are, and any a file lists, such as those of a server that is not running.
        IEnumerable<string> Tools(IReadOnlyDictionary<string, ToolRule> everywhere, IReadOnlyDictionary<string, ToolRule> here) =>
            toolNames.Where(name => !name.Contains('*'))
                .Concat(mcp.RunningToolNames()).Concat(everywhere.Keys).Concat(here.Keys)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);

        PermissionRules Rules(string file)
        {
            var everywhere = Policy.Listed(paths.PolicyFile);
            var global = file == paths.PolicyFile;
            var here = global ? everywhere : Policy.Listed(file);
            return new PermissionRules([.. Tools(everywhere, here).Select(tool =>
            {
                var held = Policy.Word(Policy.Everywhere(everywhere, tool));
                return new PermissionRule(tool, here.TryGetValue(tool, out var rule) ? Policy.Word(rule) : global ? held : null, held);
            })]);
        }

        app.MapGet(ApiV1.Permissions, IResult (string? space, string? agent) =>
        {
            if (FileOf(space, agent) is not { } file)
            {
                return NoSuchPlace();
            }

            try
            {
                return TypedResults.Ok(Rules(file));
            }
            catch (InvalidDataException exception)
            {
                return Invalid(exception.Message);
            }
        });

        app.MapPut(ApiV1.Permissions, IResult (string? space, string? agent, SetPermissionRequest request) =>
        {
            if (FileOf(space, agent) is not { } file)
            {
                return NoSuchPlace();
            }

            ToolRule? rule = request.Rule switch
            {
                "allow" => ToolRule.Allow,
                "ask" => ToolRule.Ask,
                "deny" => ToolRule.Deny,
                _ => null,
            };
            if (rule is null && request.Rule is not null)
            {
                return Invalid("A rule is allow, ask or deny, or null to take it out.");
            }

            try
            {
                if (request.Tool is null || !Rules(file).Items.Any(item => item.Tool == request.Tool))
                {
                    return Invalid("There is no tool of that name.");
                }

                Policy.Save(file, request.Tool, rule);
                LastGood.Keep(paths);
                logger.Information(
                    "The user set the rule of {Tool} to {Rule} for space {Space} and agent {Agent}", request.Tool, request.Rule, space, agent);
                return TypedResults.Ok(Rules(file));
            }
            catch (InvalidDataException exception)
            {
                return Invalid(exception.Message);
            }
        });
    }

    private static IResult NoSuchPlace() =>
        ApiProblems.Result(StatusCodes.Status404NotFound, ErrorCodes.NotFound, "There is no such space or agent.");

    private static IResult Invalid(string detail) =>
        ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, detail);
}
