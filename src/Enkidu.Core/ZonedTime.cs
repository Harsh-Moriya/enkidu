namespace Enkidu.Core;

/// <summary>The computer's clock, read in the time zone Enkidu is set to, or in the computer's when it is set to none.</summary>
public sealed class ZonedTime : TimeProvider
{
    private volatile TimeZoneInfo? _chosen;

    /// <param name="zone">As <see cref="Choose"/> takes it.</param>
    public ZonedTime(string? zone) => Choose(zone);

    /// <summary>Whether a zone is set, rather than the computer's own being followed.</summary>
    public bool IsChosen => _chosen is not null;

    public override TimeZoneInfo LocalTimeZone => _chosen ?? base.LocalTimeZone;

    /// <param name="zone">A zone the computer knows; null follows the computer's.</param>
    public void Choose(string? zone) => _chosen = zone is null ? null : TimeZoneInfo.FindSystemTimeZoneById(zone);
}
