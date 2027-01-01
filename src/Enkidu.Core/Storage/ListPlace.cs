using System.Globalization;

namespace Enkidu.Core.Storage;

/// <summary>
/// Where a list that is ordered by time was read up to, to read on from. It holds the time the last one had then, so that
/// one changed meanwhile does not move the place with it.
/// </summary>
public sealed record ListPlace(DateTimeOffset At, Guid Id)
{
    /// <summary>The place a client was given. Null when the text is not one.</summary>
    public static ListPlace? Parse(string text) =>
        text.Split('_') is [var ticks, var id]
        && long.TryParse(ticks, NumberStyles.None, CultureInfo.InvariantCulture, out var at)
        && at <= DateTimeOffset.MaxValue.UtcTicks
        && Guid.TryParseExact(id, "N", out var last)
            ? new(new DateTimeOffset(at, TimeSpan.Zero), last)
            : null;

    public override string ToString() => $"{At.UtcTicks}_{Id:N}";
}
