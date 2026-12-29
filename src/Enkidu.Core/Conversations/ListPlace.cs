using System.Globalization;
using Enkidu.Contracts;

namespace Enkidu.Core.Conversations;

/// <summary>
/// Where the list of conversations was read up to, to read on from. It holds the time the last one had then, so that one
/// written in meanwhile does not move the place with it.
/// </summary>
public sealed record ListPlace(DateTimeOffset UpdatedAt, Guid Id)
{
    public static ListPlace After(ConversationSummary last) => new(last.UpdatedAt, last.Id);

    /// <summary>The place a client was given. Null when the text is not one.</summary>
    public static ListPlace? Parse(string text) =>
        text.Split('_') is [var ticks, var id]
        && long.TryParse(ticks, NumberStyles.None, CultureInfo.InvariantCulture, out var at)
        && at <= DateTimeOffset.MaxValue.UtcTicks
        && Guid.TryParseExact(id, "N", out var chat)
            ? new(new DateTimeOffset(at, TimeSpan.Zero), chat)
            : null;

    public override string ToString() => $"{UpdatedAt.UtcTicks}_{Id:N}";
}
