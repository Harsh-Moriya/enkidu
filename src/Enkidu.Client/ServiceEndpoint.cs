namespace Enkidu.Client;

/// <summary>Where the service listens and what to present to it.</summary>
/// <param name="Address">The service's base address.</param>
/// <param name="Token">The API token; null when none has been created yet.</param>
public sealed record ServiceEndpoint(Uri Address, string? Token)
{
    /// <summary>The process of the service recorded as running there; null when none is recorded.</summary>
    public int? ProcessId { get; init; }

    /// <summary>The configured port, when the running service still listens on another.</summary>
    public int? PendingPort { get; init; }
}
