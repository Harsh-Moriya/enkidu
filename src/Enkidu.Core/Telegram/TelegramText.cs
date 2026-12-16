namespace Enkidu.Core.Telegram;

internal static class TelegramText
{
    /// <summary>Telegram refuses a message of more than this many characters.</summary>
    public const int Limit = 4096;

    /// <summary>
    /// Cuts the text into pieces that fit in a message, at a paragraph, a line or a space when there is one in the second half of
    /// the piece, and otherwise where the limit falls (never between the two halves of a surrogate pair).
    /// </summary>
    public static IReadOnlyList<string> Split(string text, int limit = Limit)
    {
        List<string> pieces = [];
        var rest = text.Trim();
        while (rest.Length > limit)
        {
            var cut = BreakIn(rest, limit);
            pieces.Add(rest[..cut].TrimEnd());
            rest = rest[cut..].TrimStart();
        }

        if (rest.Length > 0)
        {
            pieces.Add(rest);
        }

        return pieces;
    }

    private static int BreakIn(string text, int limit)
    {
        foreach (var separator in new[] { "\n\n", "\n", " " })
        {
            var at = text.LastIndexOf(separator, limit - 1, limit, StringComparison.Ordinal);
            if (at >= limit / 2)
            {
                return at;
            }
        }

        return char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit;
    }
}
