using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Agents;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Enkidu.Service;

internal static class AgentEndpoints
{
    /// <param name="toolNames">The tools the service has, so that a name an agent's file gets wrong is reported.</param>
    public static void MapAgents(this WebApplication app, EnkiduPaths paths, IReadOnlyCollection<string> toolNames) =>
        app.MapGet(ApiV1.Agents, () =>
        {
            var scan = AgentLibrary.Scan(paths);
            var unknown = scan.Agents
                .Select(agent => (agent.Name, Names: (agent.Tools ?? []).Where(tool => !toolNames.Contains(tool)).ToArray()))
                .Where(agent => agent.Names.Length > 0)
                .Select(agent => new AgentProblem(agent.Name, $"These tools do not exist and are ignored: {string.Join(", ", agent.Names)}."));
            return TypedResults.Ok(new AgentList(
                [.. scan.Agents.Select(agent => new AgentInfo(
                    agent.Id, agent.Name, agent.Description, agent.Model, agent.Reasoning, agent.Tools, agent.IsOrchestrator))],
                [.. scan.Problems, .. unknown]));
        });
}
