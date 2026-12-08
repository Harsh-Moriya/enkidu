namespace Enkidu.Contracts;

/// <summary>
/// What to write in a space's or an agent's file. Whatever is null stays as it is, and what a kind has no field for is
/// refused.
/// </summary>
/// <param name="Name">The name of a new space or agent, or the new name of one being renamed.</param>
/// <param name="Description">What it is for, on one line.</param>
/// <param name="Instructions">All of its instructions, in place of the ones it has.</param>
/// <param name="Lead">A space's lead agent.</param>
/// <param name="WorkingFolder">The full path of a space's working folder.</param>
/// <param name="Model">An agent's model, as <c>provider:model</c>.</param>
/// <param name="Reasoning">An agent's reasoning level.</param>
/// <param name="Tools">The tools an agent has; empty leaves it only those every agent has.</param>
/// <param name="DelegatesTo">The agents an agent may hand work to.</param>
/// <param name="DelegatesToSpaces">The spaces an agent may hand work to.</param>
/// <param name="Unset">Fields to take out of the file, by the names the file gives them, such as <c>working_folder</c>.</param>
public sealed record DefinitionChange(
    string? Name = null,
    string? Description = null,
    string? Instructions = null,
    string? Lead = null,
    string? WorkingFolder = null,
    string? Model = null,
    string? Reasoning = null,
    IReadOnlyList<string>? Tools = null,
    IReadOnlyList<string>? DelegatesTo = null,
    IReadOnlyList<string>? DelegatesToSpaces = null,
    IReadOnlyList<string>? Unset = null);

/// <param name="Message">What was done, and anything about it worth knowing.</param>
public sealed record DefinitionResult(string Message);
