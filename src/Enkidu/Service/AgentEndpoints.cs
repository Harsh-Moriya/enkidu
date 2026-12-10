using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Agents;
using Enkidu.Core.Spaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Enkidu.Service;

internal static class AgentEndpoints
{
    /// <param name="knownTools">The tools there are, the user's own and the MCP servers' included, so that a name an agent's file gets wrong is reported.</param>
    public static void MapAgents(this WebApplication app, EnkiduPaths paths, IReadOnlyCollection<string> knownTools) =>
        app.MapGet(ApiV1.Agents, IResult (Guid? spaceId) =>
        {
            var space = SpaceLibrary.Find(paths, spaceId);
            if (spaceId is not null && space is null)
            {
                return ApiProblems.UnknownSpace();
            }

            // Inside a space its agents go by their own names; outside, every agent is listed and told apart by its space.
            var scan = space is null ? AgentLibrary.ScanAll(paths) : AgentLibrary.Scan(paths, space.Name);
            var toolNames = knownTools.ToHashSet(StringComparer.Ordinal);
            string Name(AgentDefinition agent) => space is null ? agent.QualifiedName : agent.Name;
            var unknown = scan.Agents
                .Select(agent => (Agent: agent, Tools: (agent.Tools ?? []).Where(tool => !toolNames.Contains(tool)).ToArray()))
                .Where(entry => entry.Tools.Length > 0)
                .Select(entry => new AgentProblem(Name(entry.Agent), $"These tools do not exist and are ignored: {string.Join(", ", entry.Tools)}."));
            // A global agent works in any space, so a name that is an agent anywhere is taken to be meant.
            var agentNames = AgentLibrary.ScanAll(paths).Agents.Select(agent => agent.Name).ToHashSet();
            var spaceNames = SpaceLibrary.Scan(paths).Spaces.Select(listed => listed.Name).ToHashSet();
            var nobody = scan.Agents
                .Select(agent => (Agent: agent, Names: (string[])
                [
                    .. (agent.DelegatesTo ?? []).Where(name => !agentNames.Contains(name)),
                    .. (agent.DelegatesToSpaces ?? []).Where(name => !spaceNames.Contains(name)),
                ]))
                .Where(entry => entry.Names.Length > 0)
                .Select(entry => new AgentProblem(Name(entry.Agent), $"There is nothing to hand work to by these names: {string.Join(", ", entry.Names)}."));
            return TypedResults.Ok(new AgentList(
                [.. scan.Agents.Select(agent => new AgentInfo(
                    agent.Id, Name(agent), agent.Description, agent.Model, agent.Reasoning, agent.Tools, agent.IsOrchestrator, agent.Space))],
                [.. scan.Problems, .. unknown, .. nobody]));
        });
}
