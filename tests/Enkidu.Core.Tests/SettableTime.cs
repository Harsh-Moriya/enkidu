namespace Enkidu.Core.Tests;

/// <summary>A clock a test sets, forwards or back.</summary>
internal sealed class SettableTime : TimeProvider
{
    public DateTimeOffset Now { get; set; }

    public override DateTimeOffset GetUtcNow() => Now;
}
