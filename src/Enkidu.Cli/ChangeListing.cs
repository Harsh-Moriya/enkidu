using System.Globalization;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>How the recorded changes are shown in a terminal, and how a short id is turned back into one.</summary>
internal static class ChangeListing
{
    private const int FewestIdCharacters = 4;

    private const int MostFound = 500;

    /// <summary>A line for each change, cleared of what would steer the terminal, as summaries and chat titles come from anyone.</summary>
    /// <param name="local">The time zone the times are shown in.</param>
    public static IEnumerable<string> Lines(ChangeList changes, TimeZoneInfo local) =>
        (changes.Items.Count == 0
            ? ["There are no changes. A change an agent or a command makes to memory, knowledge, skills, agents or spaces is listed here."]
            : changes.Items.Select(change =>
                $"{ChatListing.ShortId(change.Id)}  {Time(change.CreatedAt, local)}  {change.Kind,-9}  {change.Summary}{Where(change)}"))
        .Select(TerminalText.Clean);

    /// <summary>Everything known about one change, and what it did to the files.</summary>
    public static IEnumerable<string> Details(ChangeText change, TimeZoneInfo local)
    {
        var info = change.Change;
        List<string> lines =
        [
            info.Summary,
            $"Id {info.Id}",
            $"Made {Time(info.CreatedAt, local)}, {info.Kind}{(info.Space is null ? "" : $", space {info.Space}")}",
        ];
        if (info.ConversationId is { } chat)
        {
            lines.Add($"Chat: {info.ConversationTitle ?? "(untitled)"}, {chat}");
        }

        if (info.UndoesId is { } undoes)
        {
            lines.Add($"It took back {undoes}.");
        }

        if (info.UndoneAt is { } undone)
        {
            lines.Add($"Taken back {Time(undone, local)}.");
        }

        lines.Add("");
        lines.AddRange(change.Diff.Split('\n'));
        return lines.Select(TerminalText.Clean);
    }

    /// <summary>The change a person means by its full id or the end of one that no other change shares.</summary>
    /// <exception cref="ServiceException">There is no such change, or the text fits several.</exception>
    public static async Task<ChangeInfo> FindAsync(ServiceClient service, string text, CancellationToken cancellationToken)
    {
        text = text.Trim();
        if (Guid.TryParse(text, out var id))
        {
            return (await service.GetChangeAsync(id, cancellationToken)).Change;
        }

        var ending = text.Replace("-", "", StringComparison.Ordinal).ToLowerInvariant();
        if (ending.Length >= FewestIdCharacters && ending.All(char.IsAsciiHexDigit))
        {
            var matching = (await service.ListChangesAsync(cancellationToken, limit: MostFound)).Items
                .Where(change => change.Id.ToString("N").EndsWith(ending, StringComparison.Ordinal)).ToArray();
            switch (matching)
            {
                case [var only]:
                    return only;
                case { Length: > 1 }:
                    throw new ServiceException($"{matching.Length} changes have ids ending in {text}. Give more of the id.");
            }
        }

        throw new ServiceException($"No change has an id ending {text}. \"enkidu changes\" lists them.");
    }

    private static string Where(ChangeInfo change) =>
        (change.Space is null ? "" : $"  [space {change.Space}]")
        + (change.ConversationId is null ? "" : $"  [chat: {change.ConversationTitle ?? ChatListing.ShortId(change.ConversationId.Value)}]")
        + (change.UndoneAt is null ? "" : "  (undone)");

    private static string Time(DateTimeOffset at, TimeZoneInfo local) =>
        TimeZoneInfo.ConvertTime(at, local).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
