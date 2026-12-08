using Enkidu.Core.Agents;
using Enkidu.Core.Spaces;

namespace Enkidu.Core.Conversations;

/// <summary>Who answers a turn, and in which space.</summary>
/// <param name="Agent">Who answers.</param>
/// <param name="Space">The conversation's space; null when it is in none.</param>
/// <param name="Incomplete">Whether the conversation's space or agent could not be had, so that its policy is not known.</param>
/// <param name="Caller">Who handed the turn its work; null when a person asked for it.</param>
/// <param name="SubAgent">Whether the turn is the job a sub-agent was started for.</param>
public sealed record TurnScope(
    AgentDefinition Agent, SpaceDefinition? Space = null, bool Incomplete = false, TurnScope? Caller = null, bool SubAgent = false)
{
    internal static TurnScope Lead { get; } = new(AgentDefinition.BuiltIn);

    /// <summary>
    /// Reads the files afresh. A space that can no longer be found adds nothing, and an agent that can no longer be had
    /// leaves the turn to the lead agent.
    /// </summary>
    public static TurnScope Of(EnkiduPaths paths, QueuedTurn turn) =>
        Of(paths, turn.AgentId, turn.SpaceId) with { Caller = CallerOf(paths, turn.By), SubAgent = turn.IsSubAgent };

    private static TurnScope? CallerOf(EnkiduPaths paths, HandedBy? by) =>
        by is null ? null : Of(paths, by.AgentId, by.SpaceId) with { Caller = CallerOf(paths, by.By) };

    private static TurnScope Of(EnkiduPaths paths, Guid? agentId, Guid? spaceId)
    {
        var space = SpaceLibrary.Find(paths, spaceId);
        var agent = AgentLibrary.Resolve(paths, agentId, space?.Name);
        var incomplete = (spaceId is not null && space is null) || (agentId is { } wanted && agent.Id != wanted);
        return new TurnScope(agent, space, incomplete);
    }
}
