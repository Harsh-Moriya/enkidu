namespace Enkidu.Contracts;

/// <summary>Whether a file is where the catalog last saw it.</summary>
public static class FileStates
{
    /// <summary>The file is there.</summary>
    public const string Present = "present";

    /// <summary>The file was there and is gone, as when it was deleted by hand.</summary>
    public const string Missing = "missing";

    /// <summary>The file was removed through Enkidu, which moved it into <c>removed/</c>.</summary>
    public const string Removed = "removed";

    public static readonly IReadOnlyList<string> All = [Present, Missing, Removed];
}

/// <summary>A file an agent made, or that was put in a files folder, and what is known about it.</summary>
/// <param name="Path">Where it is, relative to the home folder, with forward slashes.</param>
/// <param name="Name">Its file name.</param>
/// <param name="Description">What it holds, on one line; null until someone says.</param>
/// <param name="MediaType">What kind of file it is, as the content route serves it.</param>
/// <param name="SizeBytes">How big it was when last seen.</param>
/// <param name="Sha256">Of its content when last seen, in lower case hex; empty for a file too big to be hashed (64 MiB).</param>
/// <param name="Space">The space whose files folder holds it; null for the folder that works everywhere.</param>
/// <param name="ConversationId">The chat that made it, or last changed it; null for a file put there by hand.</param>
/// <param name="ConversationTitle">The title of that chat; null when it has none yet.</param>
/// <param name="RunId">The task run behind that chat, if there is one.</param>
/// <param name="Task">The name of that run's task, as <c>space:name</c> for a space's.</param>
/// <param name="AgentId">The agent that made it; null for the lead agent or no one.</param>
/// <param name="FullPath">Where it is on this computer, which a program running here can open.</param>
public sealed record AgentFile(
    Guid Id,
    string Path,
    string Name,
    string? Description,
    string MediaType,
    long SizeBytes,
    string Sha256,
    string State,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    Guid? SpaceId = null,
    string? Space = null,
    Guid? ConversationId = null,
    string? ConversationTitle = null,
    Guid? RunId = null,
    Guid? TaskId = null,
    string? Task = null,
    Guid? AgentId = null,
    string? FullPath = null);

/// <param name="Next">Where to read on from, as <c>before</c>; null when there are no more.</param>
/// <param name="Total">How many there are in all; said only with the first page of a list that is read in pages.</param>
public sealed record AgentFileList(IReadOnlyList<AgentFile> Items, string? Next = null, int? Total = null);

/// <summary>
/// A change to a file. Whatever is null stays as it is. <paramref name="Name"/> renames the file where it is, and
/// <paramref name="Path"/> moves it, to a path inside the same files folder; they are not given together.
/// </summary>
/// <param name="Name">The new file name.</param>
/// <param name="Path">The new path, relative to the files folder it is in, with forward slashes.</param>
/// <param name="Description">What it holds, on one line; an empty text takes the description away.</param>
public sealed record AgentFileChange(string? Name = null, string? Path = null, string? Description = null);
