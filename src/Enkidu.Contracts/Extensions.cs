namespace Enkidu.Contracts;

/// <summary>Something an extension says about itself.</summary>
public sealed record ExtensionLine(string Label, string Value);

/// <param name="Name">The name of its folder.</param>
/// <param name="Version">The Enkidu version it was built for; null when that could not be read.</param>
/// <param name="Problem">Why it is not loaded; null when it is.</param>
/// <param name="Lines">What it says about itself, when it is loaded.</param>
public sealed record ExtensionInfo(string Name, string? Version, string? Problem, IReadOnlyList<ExtensionLine> Lines);

/// <param name="Folder">Where a folder for an extension goes.</param>
public sealed record ExtensionList(IReadOnlyList<ExtensionInfo> Items, string Folder);
