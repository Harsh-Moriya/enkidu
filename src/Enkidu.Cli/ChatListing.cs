using System.Globalization;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>How saved chats are shown in a terminal, and how a short id is turned back into one.</summary>
internal static class ChatListing
{
    private const int ShortIdLength = 8;

    private const int FewestIdCharacters = 4;

    private const int LongestShown = 70;

    private const int LongestSnippet = 110;

    private const int MostSearched = 1000;

    /// <summary>The last characters of the id. The start of a version 7 id is its time, the same for weeks.</summary>
    public static string ShortId(Guid id) => id.ToString("N")[^ShortIdLength..];

    /// <summary>One line per chat, and under it the passage a search matched.</summary>
    public static IEnumerable<string> Lines(IEnumerable<ConversationSummary> chats, TimeZoneInfo? zone = null)
    {
        foreach (var chat in chats)
        {
            var when = TimeZoneInfo.ConvertTime(chat.UpdatedAt, zone ?? TimeZoneInfo.Local).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            var name = OneLine(chat.Title ?? chat.Preview ?? "(empty)", LongestShown);
            yield return $"{ShortId(chat.Id)}  {when}  {name}{(chat.ArchivedAt is null ? "" : "  [archived]")}";
            if (chat.Snippet is not null)
            {
                yield return $"{new string(' ', ShortIdLength + 2)}{OneLine(chat.Snippet, LongestSnippet)}";
            }
        }
    }

    /// <summary>The chat a person means by a full id, or by the end of one that no other chat shares.</summary>
    /// <exception cref="ServiceException">There is no such chat, or the text fits several.</exception>
    public static async Task<Guid> FindAsync(ServiceClient service, string text, CancellationToken cancellationToken)
    {
        text = text.Trim();
        if (Guid.TryParse(text, out var whole))
        {
            return whole;
        }

        var ending = text.Replace("-", "", StringComparison.Ordinal).ToLowerInvariant();
        if (ending.Length < FewestIdCharacters || !ending.All(char.IsAsciiHexDigit))
        {
            throw new ServiceException($"\"{text}\" is not a chat id. Give the id from the list, or at least {FewestIdCharacters} characters of its end.");
        }

        var chats = await service.ListConversationsAsync(ArchiveFilters.All, query: null, MostSearched, cancellationToken);
        var matching = chats.Where(chat => chat.Id.ToString("N").EndsWith(ending, StringComparison.Ordinal)).ToArray();
        return matching switch
        {
            [var only] => only.Id,
            [] => throw new ServiceException($"No chat has an id ending in {text}. \"enkidu chats list --all\" shows them."),
            _ => throw new ServiceException($"{matching.Length} chats have ids ending in {text}. Give more of the id."),
        };
    }

    private static string OneLine(string text, int most)
    {
        var line = string.Join(' ', TerminalText.Clean(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (line.Length <= most)
        {
            return line;
        }

        var end = char.IsHighSurrogate(line[most - 4]) ? most - 4 : most - 3;
        return line[..end] + "...";
    }
}
