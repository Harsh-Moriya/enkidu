using System.Text.Json.Serialization;

namespace Enkidu.Core.Changes;

/// <summary>A file a change wrote.</summary>
/// <param name="Path">Relative to the home folder, with forward slashes, where the file is once the change's moves are made.</param>
/// <param name="Before">The text it held; null for a file the change made.</param>
/// <param name="After">The text it holds now.</param>
public sealed record FileEdit(string Path, string? Before, string After);

/// <summary>A file or folder a change moved, or a folder it made.</summary>
/// <param name="From">Where it was, relative to the home folder; null for a folder that did not exist before.</param>
/// <param name="To">Where it is now.</param>
public sealed record FolderMove(string? From, string To);

/// <summary>A line of a memory file that a change added, replaced or removed.</summary>
/// <param name="Path">The memory file, relative to the home folder.</param>
/// <param name="Removed">The line that was taken out, as it was written; null for a line that was only added.</param>
/// <param name="Added">The line that was put in; null for a line that was only removed.</param>
public sealed record LineEdit(string Path, string? Removed, string? Added);

/// <summary>What a change did to the files: made in this order, moves first and then the files.</summary>
/// <param name="Root">The folder above which a folder a move or an undo leaves empty is kept; null keeps every one.</param>
/// <param name="Lines">For a change to a memory file: the lines, which are what is taken back, whatever else was saved since.</param>
public sealed record ChangeDetail(
    IReadOnlyList<FolderMove> Moves, IReadOnlyList<FileEdit> Files, string? Root = null, IReadOnlyList<LineEdit>? Lines = null);

/// <summary>A change that has been worked out and not yet made.</summary>
/// <param name="Kind">One of <see cref="Enkidu.Contracts.ChangeKinds"/>.</param>
/// <param name="SpaceId">The space whose files change; null for what works everywhere.</param>
/// <param name="Summary">What it is, on one line, for a list.</param>
/// <param name="Done">What the person who asked is told once it is made.</param>
public sealed record HomeChange(string Kind, Guid? SpaceId, string Summary, string Done, ChangeDetail Detail);

/// <summary>A change to put to the user, and to make once they agree.</summary>
/// <param name="Summary">What the user is asked to allow: the files as they would be, and what that opens up.</param>
public sealed record HomePlan(string Summary, HomeChange Change);

/// <summary>Who asked for a change.</summary>
/// <param name="ConversationId">The chat; null for the user, with a command or the API.</param>
public readonly record struct ChangeOrigin(Guid? ConversationId = null);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ChangeDetail))]
internal sealed partial class ChangeDetailJson : JsonSerializerContext;
