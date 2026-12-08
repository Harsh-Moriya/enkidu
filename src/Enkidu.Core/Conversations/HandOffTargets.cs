using Enkidu.Core.Agents;
using Enkidu.Core.Spaces;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Conversations;

/// <summary>Who a turn may hand work to.</summary>
/// <param name="Agents">The agents it can name.</param>
/// <param name="Spaces">The spaces it can name.</param>
public sealed record HandOffTargets(IReadOnlyList<AgentDefinition> Agents, IReadOnlyList<SpaceDefinition> Spaces)
{
    /// <summary>How many hand-offs deep work can go.</summary>
    internal const int Deepest = 3;

    public bool IsEmpty => Agents.Count == 0 && Spaces.Count == 0;

    /// <summary>
    /// The lead agent may hand to every other agent and every space unless its file says otherwise, and any other agent
    /// only to what its file names. Work in a space stays in that space.
    /// </summary>
    public static HandOffTargets Of(EnkiduPaths paths, TurnScope scope)
    {
        var depth = 0;
        for (var caller = scope.Caller; caller is not null; caller = caller.Caller)
        {
            depth++;
        }

        // A sub-agent passes nothing on.
        if (depth >= Deepest || scope.SubAgent)
        {
            return new HandOffTargets([], []);
        }

        var self = scope.Agent;
        bool May(IReadOnlyList<string>? listed, string name) => listed?.Contains(name) ?? self.IsOrchestrator;
        var agents = AgentLibrary.Scan(paths, scope.Space?.Name).Agents
            .Where(other => other.QualifiedName != self.QualifiedName && May(self.DelegatesTo, other.Name));
        // A chat whose space cannot be had is not known to be outside every space.
        var spaces = scope.Space is null && !scope.Incomplete
            ? SpaceLibrary.Scan(paths).Spaces.Where(space => May(self.DelegatesToSpaces, space.Name))
            : [];
        return new HandOffTargets([.. agents], [.. spaces]);
    }

    /// <summary>Who would do the work asked for, and in which space.</summary>
    /// <param name="paths">Where the agents and spaces are.</param>
    /// <param name="scope">Who is asking.</param>
    /// <param name="agent">The agent named; null for a space's lead.</param>
    /// <param name="space">The space named; null for work that stays where it is.</param>
    /// <exception cref="ToolException">The caller may not hand work there.</exception>
    internal static (AgentDefinition Agent, SpaceDefinition? Space) Resolve(EnkiduPaths paths, TurnScope scope, string? agent, string? space)
    {
        var targets = Of(paths, scope);
        // Naming the space one is already in asks for nothing more.
        if (space is null || space == scope.Space?.Name)
        {
            var found = targets.Agents.FirstOrDefault(other => other.Name == agent)
                ?? throw new ToolException(
                    (agent is null ? "Name an agent or a space to hand the work to. " : $"You cannot hand work to an agent named {agent}. ")
                    + targets.Choices());
            return (found, scope.Space);
        }

        var target = targets.Spaces.FirstOrDefault(listed => listed.Name == space)
            ?? throw new ToolException($"You cannot hand work to the space {space}. {targets.Choices()}");
        // The lead agent comes first.
        var inside = AgentLibrary.Scan(paths, target.Name).Agents;
        if (agent is null)
        {
            return (inside.FirstOrDefault(other => other.Name == target.Lead) ?? inside[0], target);
        }

        // The space's own agents, the lead agent, and those the caller could hand to anyway.
        var named = inside.FirstOrDefault(other => other.Name == agent
                && (other.Space == target.Name || other.IsOrchestrator || targets.Agents.Any(listed => listed.QualifiedName == other.QualifiedName)))
            ?? throw new ToolException($"The space {space} has no agent named {agent} that you can hand to. Leave agent out to hand to its lead.");
        return (named, target);
    }

    private string Choices()
    {
        string?[] choices =
        [
            Agents.Count == 0 ? null : $"agents: {string.Join(", ", Agents.Select(agent => agent.Name))}",
            Spaces.Count == 0 ? null : $"spaces: {string.Join(", ", Spaces.Select(space => space.Name))}",
        ];
        return IsEmpty ? "There is nobody you can hand work to." : $"You can hand to {string.Join("; ", choices.OfType<string>())}.";
    }
}
