namespace Enkidu.Contracts;

/// <summary>Whether the user has said a custom tool may run as it is.</summary>
public static class ToolTrust
{
    /// <summary>The tool is as it was when the user trusted it.</summary>
    public const string Trusted = "trusted";

    /// <summary>The user has not been asked about the tool yet.</summary>
    public const string New = "new";

    /// <summary>The tool's folder has changed since the user trusted it.</summary>
    public const string Changed = "changed";
}

/// <summary>A tool the user wrote, which the model can call.</summary>
/// <param name="Name">The tool's folder name, which is what the model calls it.</param>
/// <param name="Space">The space it belongs to; null for a tool that works everywhere.</param>
/// <param name="Trust">One of <see cref="ToolTrust"/>: the next call asks first unless it is <c>trusted</c>.</param>
/// <param name="Secrets">The names of the secrets it is given.</param>
public sealed record CustomToolInfo(string Name, string Description, string? Space, string Trust, IReadOnlyList<string> Secrets);

/// <summary>A tool folder that was left out, and why.</summary>
/// <param name="Folder">The folder's name, with its space in front when it is a space's.</param>
/// <param name="Reason">What is wrong with its <c>TOOL.md</c> or the folder.</param>
public sealed record CustomToolProblem(string Folder, string Reason);

public sealed record CustomToolList(IReadOnlyList<CustomToolInfo> Items, IReadOnlyList<CustomToolProblem> Problems);
