namespace Enkidu.Contracts;

/// <param name="Sandbox">How programs run for the model are confined; null from a service older than the field.</param>
/// <param name="Home">The home folder the service serves, links followed; null from a service older than the field.</param>
/// <param name="TimeZone">The time zone the service keeps; null from a service older than the field.</param>
public sealed record ServiceStatus(
    string Version, int ApiVersion, int ProcessId, SandboxStatus? Sandbox = null, string? Home = null, TimeZoneSetting? TimeZone = null);

/// <param name="Id">The zone's name, such as <c>Europe/London</c>.</param>
/// <param name="Set">Whether it was set, rather than being the zone of the computer the service is on.</param>
/// <param name="Now">The time there when this was said.</param>
public sealed record TimeZoneSetting(string Id, bool Set, DateTimeOffset Now);

/// <param name="TimeZone">The zone's name; null goes back to the zone of the computer the service is on.</param>
public sealed record SetTimeZoneRequest(string? TimeZone);

/// <summary>Whether the service confines the programs it runs for the model, as <c>config.yaml</c> sets it.</summary>
/// <param name="Mode"><c>auto</c>, <c>required</c> or <c>off</c>, for chats whose space says nothing.</param>
/// <param name="Network">Whether confined programs may reach the network, where a space says nothing.</param>
/// <param name="Available">Whether this computer can confine them.</param>
/// <param name="Reason">Why it cannot; null when it can.</param>
/// <param name="Limits">Whether confined runs are held to the memory and process limits.</param>
/// <param name="MemoryMb">The memory limit of one run, in megabytes.</param>
/// <param name="Processes">The process limit of one run.</param>
public sealed record SandboxStatus(string Mode, bool Network, bool Available, string? Reason, bool Limits, int MemoryMb, int Processes);
