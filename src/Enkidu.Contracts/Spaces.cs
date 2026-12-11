namespace Enkidu.Contracts;

/// <summary>A space: instructions, memory, skills, agents and a working folder on top of what works everywhere.</summary>
/// <param name="Id">The space's permanent id, kept in its file; what a conversation records.</param>
/// <param name="Name">The space's folder name, which is what <c>--space</c> and <c>/space</c> take.</param>
/// <param name="Description">What work belongs there, on one line.</param>
/// <param name="Lead">The agent that answers a chat that names none; null for the lead agent.</param>
/// <param name="WorkingDirectory">The folder a chat of the space works in; null when the space sets none.</param>
/// <param name="Sandbox"><c>auto</c>, <c>required</c> or <c>off</c> as the space sets it; null leaves it to <c>config.yaml</c>.</param>
/// <param name="SandboxNetwork">Whether the space lets confined programs reach the network; null leaves it to <c>config.yaml</c>.</param>
public sealed record SpaceInfo(
    Guid Id, string Name, string Description, string? Lead, string? WorkingDirectory, string? Sandbox = null, bool? SandboxNetwork = null);

/// <summary>What is wrong with a space folder. The space is left out of the list unless the reason says its fault is ignored.</summary>
/// <param name="Folder">The folder's name.</param>
/// <param name="Reason">What is wrong with its <c>SPACE.md</c>.</param>
public sealed record SpaceProblem(string Folder, string Reason);

/// <param name="Items">The spaces by name.</param>
public sealed record SpaceList(IReadOnlyList<SpaceInfo> Items, IReadOnlyList<SpaceProblem> Problems);
