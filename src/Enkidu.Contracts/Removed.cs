namespace Enkidu.Contracts;

/// <summary>What something that was moved aside is.</summary>
public static class RemovedKinds
{
    public const string File = "file";

    public const string Task = "task";

    public const string Tool = "tool";

    public const string Agent = "agent";

    public const string Skill = "skill";

    public const string Space = "space";

    public const string Knowledge = "knowledge";

    /// <summary>What was put among the removed by hand, or is of no kind above.</summary>
    public const string Other = "other";
}

/// <summary>Something that was moved aside, and can be put back or deleted for good.</summary>
/// <param name="Path">Where it is now, relative to the home folder. Restoring and deleting take it.</param>
/// <param name="Kind">One of <see cref="RemovedKinds"/>.</param>
/// <param name="Name">What it was called.</param>
/// <param name="RemovedAt">When it was moved aside.</param>
/// <param name="SizeBytes">What it takes on disk.</param>
/// <param name="Space">The space it was in; null for none.</param>
/// <param name="CanRestore">Whether it can be put back at all.</param>
/// <param name="Taken">Whether something else stands where it was, so that it cannot be put back now.</param>
/// <param name="Guessed">Whether where it goes back to was read from its name, as nothing recorded it.</param>
/// <param name="Draft">Whether it is a folder a tool was written in, and not an installed tool.</param>
public sealed record RemovedEntry(
    string Path,
    string Kind,
    string Name,
    DateTimeOffset RemovedAt,
    long SizeBytes,
    string? Space = null,
    bool CanRestore = true,
    bool Taken = false,
    bool Guessed = false,
    bool Draft = false);

public sealed record RemovedList(IReadOnlyList<RemovedEntry> Items);

/// <param name="Text">The start of what it holds; null where that is not text.</param>
public sealed record RemovedPreview(string? Text);

public sealed record RestoreRemovedRequest(string Path);

/// <param name="Paths">The paths of what is to be deleted, as the list gave them.</param>
public sealed record DeleteRemovedRequest(IReadOnlyList<string> Paths);
