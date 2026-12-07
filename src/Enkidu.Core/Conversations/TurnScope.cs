using Enkidu.Core.Agents;
using Enkidu.Core.Spaces;

namespace Enkidu.Core.Conversations;

/// <summary>Who answers a turn, and in which space.</summary>
public sealed record TurnScope(AgentDefinition Agent, SpaceDefinition? Space = null)
{
    internal static TurnScope Lead { get; } = new(AgentDefinition.BuiltIn);

    /// <summary>
    /// Reads the files afresh. A space that can no longer be found adds nothing, and an agent that can no longer be had
    /// leaves the turn to the lead agent.
    /// </summary>
    public static TurnScope Of(EnkiduPaths paths, QueuedTurn turn)
    {
        var space = SpaceLibrary.Find(paths, turn.SpaceId);
        return new TurnScope(AgentLibrary.Resolve(paths, turn.AgentId, space?.Name), space);
    }
}
