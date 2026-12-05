namespace Enkidu.Cli;

/// <summary>Where the service listens and what to present to it.</summary>
/// <param name="Address">The service's base address.</param>
/// <param name="Token">The API token; null when none has been created yet.</param>
public sealed record ServiceEndpoint(Uri Address, string? Token);
