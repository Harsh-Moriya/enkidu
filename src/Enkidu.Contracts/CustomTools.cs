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
/// <param name="Update">The folder of an update Enkidu wrote for it, which is not installed; null when there is none.</param>
public sealed record CustomToolInfo(
    string Name, string Description, string? Space, string Trust, IReadOnlyList<string> Secrets, string? Update = null);

/// <summary>A tool folder that was left out, and why.</summary>
/// <param name="Folder">The folder's name, with its space in front when it is a space's.</param>
/// <param name="Reason">What is wrong with its <c>TOOL.md</c> or the folder.</param>
public sealed record CustomToolProblem(string Folder, string Reason);

public sealed record CustomToolList(IReadOnlyList<CustomToolInfo> Items, IReadOnlyList<CustomToolProblem> Problems);

/// <summary>What a tool's <c>TOOL.md</c> says, as the app edits it.</summary>
/// <param name="Command">The program and its arguments, run in the tool's folder.</param>
/// <param name="Parameters">The arguments the model may give, as a JSON schema of an object.</param>
public sealed record CustomToolForm(
    string Description,
    IReadOnlyList<string> Command,
    System.Text.Json.JsonElement Parameters,
    IReadOnlyList<string> Secrets,
    int TimeoutSeconds = 60,
    bool Network = false);

/// <summary>One file of a tool's folder.</summary>
/// <param name="Text">Null for a file that is not text, or is too long to be read on a screen.</param>
public sealed record ToolFileText(string Path, string? Text, long Bytes);

/// <summary>A tool's folder, or one that would become a tool.</summary>
/// <param name="Form">Null when <c>TOOL.md</c> cannot be used, and <paramref name="Problem"/> says why.</param>
/// <param name="Trust">One of <see cref="ToolTrust"/>; null for a folder that is not yet a tool.</param>
/// <param name="Fingerprint">Of the whole folder, so that only what was shown is installed; null when it cannot be read whole.</param>
/// <param name="Update">For a folder that updates a tool, what it would change.</param>
/// <param name="Draft">For a tool, the folder of an update that is ready for it.</param>
public sealed record CustomToolDetails(
    string Name,
    CustomToolForm? Form,
    string? Problem,
    string? Trust,
    IReadOnlyList<SecretState> Secrets,
    IReadOnlyList<ToolFileText> Files,
    string? Fingerprint,
    CustomToolUpdate? Update = null,
    string? Draft = null);

/// <summary>One file an update would change.</summary>
/// <param name="Diff">The lines removed and added; null for a file that cannot be shown as text.</param>
public sealed record ToolFileChange(string Path, string? Diff);

/// <summary>What installing a folder Enkidu wrote would change in the tool it updates.</summary>
/// <param name="Space">The space of the tool; null for one that works everywhere.</param>
/// <param name="Replaces">The fingerprint of the installed folder the differences were taken against.</param>
/// <param name="Wider">What the new version may reach that the old one cannot, such as the network.</param>
/// <param name="Why">What the new version's notes say that the old ones did not.</param>
/// <param name="Approves">Updating counts as approving the new version, so that its first use does not ask.</param>
public sealed record CustomToolUpdate(
    string? Space, string Replaces, IReadOnlyList<ToolFileChange> Files, IReadOnlyList<string> Wider, string? Why, bool Approves);

/// <param name="ScriptFile">A file of the tool's folder to write, by its name alone; null to write only <c>TOOL.md</c>.</param>
/// <param name="Secrets">Values to store in <c>secrets.env</c>, for names the tool uses. One left out stays as it is.</param>
/// <param name="Create">Refuses to replace a tool that has the name already.</param>
public sealed record SaveCustomToolRequest(
    CustomToolForm Form,
    string? ScriptFile = null,
    string? ScriptText = null,
    IReadOnlyDictionary<string, string>? Secrets = null,
    bool Create = false);

/// <summary>A folder among Enkidu's files that holds a <c>TOOL.md</c>, and so can be installed as a custom tool.</summary>
/// <param name="Folder">Its full path, which names it in the other requests.</param>
/// <param name="Update">It was written after the installed tool of its name, and replaces it.</param>
/// <param name="Space">The space of the tool it updates; null for one that works everywhere.</param>
public sealed record ToolDraftInfo(
    string Folder, string Name, string Description, string? Problem, bool Update = false, string? Space = null);

public sealed record ToolDraftList(IReadOnlyList<ToolDraftInfo> Items);

/// <param name="Fingerprint">That of the folder as it was shown; a folder changed since is not installed.</param>
/// <param name="Space">The space it is installed in; null for one that works everywhere.</param>
/// <param name="Replace">Puts it in place of a tool of the same name.</param>
/// <param name="Replaces">For an update, the fingerprint of the installed folder the differences were shown against.</param>
public sealed record InstallToolRequest(
    string Folder, string Fingerprint, string? Space = null, IReadOnlyDictionary<string, string>? Secrets = null, bool Replace = false,
    string? Replaces = null);
