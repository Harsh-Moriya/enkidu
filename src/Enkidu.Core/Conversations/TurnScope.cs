using Enkidu.Core.Agents;
using Enkidu.Core.Spaces;

namespace Enkidu.Core.Conversations;

/// <summary>Who answers a turn, and in which space.</summary>
/// <param name="Agent">Who answers.</param>
/// <param name="Space">The conversation's space; null when it is in none.</param>
/// <param name="Incomplete">Whether the conversation's space or agent could not be had, so that its policy is not known.</param>
public sealed record TurnScope(AgentDefinition Agent, SpaceDefinition? Space = null, bool Incomplete = false)
{
    internal static TurnScope Lead { get; } = new(AgentDefinition.BuiltIn);

    /// <summary>
    /// Reads the files afresh. A space that can no longer be found adds nothing, and an agent that can no longer be had
    /// leaves the turn to the lead agent.
    /// </summary>
    public static TurnScope Of(EnkiduPaths paths, QueuedTurn turn)
    {
        var space = SpaceLibrary.Find(paths, turn.SpaceId);
        var agent = AgentLibrary.Resolve(paths, turn.AgentId, space?.Name);
        var incomplete = (turn.SpaceId is not null && space is null) || (turn.AgentId is { } wanted && agent.Id != wanted);
        return new TurnScope(agent, space, incomplete);
    }
}
