namespace Enkidu.Contracts;

/// <summary>An agent a chat can be had with.</summary>
/// <param name="Id">The agent's permanent id, kept in its file; what a conversation records.</param>
/// <param name="Name">What <c>--agent</c> and <c>/agent</c> take: the agent's folder name, and <c>space:name</c> for a space's agent listed outside its space.</param>
/// <param name="Description">What the agent is for, on one line.</param>
/// <param name="Model">The model its chats start with, as <c>provider:model</c>; null when it uses the service's default.</param>
/// <param name="Reasoning">One of <see cref="ReasoningLevels"/>; null leaves it to the configuration and the model.</param>
/// <param name="Tools">The tools it is offered besides <c>load_skill</c>; null when it is offered them all.</param>
/// <param name="Orchestrator">Whether it is the lead agent, whose chats record no agent.</param>
/// <param name="Space">The space it belongs to; null for an agent that works everywhere.</param>
public sealed record AgentInfo(
    Guid Id,
    string Name,
    string Description,
    string? Model,
    string? Reasoning,
    IReadOnlyList<string>? Tools,
    bool Orchestrator,
    string? Space = null);

/// <summary>What is wrong with an agent folder. The agent is left out of the list unless the reason says its fault is ignored.</summary>
/// <param name="Folder">The folder's name.</param>
/// <param name="Reason">What is wrong with its <c>AGENT.md</c>, or with a tool it names.</param>
public sealed record AgentProblem(string Folder, string Reason);

/// <param name="Items">The lead agent first, then the others by name.</param>
public sealed record AgentList(IReadOnlyList<AgentInfo> Items, IReadOnlyList<AgentProblem> Problems);
