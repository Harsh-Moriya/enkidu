using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>How the agents are shown and found.</summary>
internal static class AgentListing
{
    /// <summary>A line for each agent and each problem, cleared of what would steer the terminal, as the files are anyone's.</summary>
    public static IEnumerable<string> Lines(AgentList agents) => Listed(agents).Select(TerminalText.Clean);

    private static IEnumerable<string> Listed(AgentList agents)
    {
        foreach (var agent in agents.Items)
        {
            var model = agent.Model is null ? "" : $" [{agent.Model}]";
            yield return $"{agent.Name}{(agent.Orchestrator ? " (lead)" : "")}  {agent.Description}{model}";
        }

        foreach (var problem in agents.Problems)
        {
            yield return $"(Problem: {problem.Folder}. {problem.Reason})";
        }
    }

    /// <summary>The agent of that name: inside a space the space's own names, and outside <c>space:name</c> for a space's agent.</summary>
    /// <exception cref="ServiceException">There is none.</exception>
    public static async Task<AgentInfo> FindAsync(ServiceClient service, string name, CancellationToken cancellationToken, Guid? spaceId = null)
    {
        var agents = await service.ListAgentsAsync(cancellationToken, spaceId);
        return agents.Items.FirstOrDefault(agent => agent.Name == name)
            ?? throw new ServiceException(
                $"There is no agent named {name}. The agents are: {string.Join(", ", agents.Items.Select(agent => agent.Name))}.");
    }
}
