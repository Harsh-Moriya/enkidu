namespace Enkidu.Contracts;

/// <summary>Something an extension says about itself.</summary>
public sealed record ExtensionLine(string Label, string Value);

/// <param name="Name">The name of its folder.</param>
/// <param name="Version">The Enkidu version it was built for; null when that could not be read.</param>
/// <param name="Problem">Why it is not loaded; null when it is.</param>
/// <param name="Lines">What it says about itself, when it is loaded.</param>
public sealed record ExtensionInfo(string Name, string? Version, string? Problem, IReadOnlyList<ExtensionLine> Lines);

/// <summary>Something that can do tasks in place of Enkidu's own agents.</summary>
/// <param name="Name">What a task names it by.</param>
/// <param name="Title">What it is called.</param>
public sealed record RunnerInfo(string Name, string Title);

/// <param name="Folder">Where a folder for an extension goes.</param>
/// <param name="Runners">The runners a task can name.</param>
public sealed record ExtensionList(IReadOnlyList<ExtensionInfo> Items, string Folder, IReadOnlyList<RunnerInfo> Runners);
