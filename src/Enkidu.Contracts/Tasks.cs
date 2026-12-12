namespace Enkidu.Contracts;

/// <summary>What is wrong with a task file. The task is left out of the list.</summary>
/// <param name="Name">The task's name, <c>space:name</c> for a space's.</param>
/// <param name="Reason">What is wrong with the file.</param>
public sealed record TaskProblem(string Name, string Reason);
