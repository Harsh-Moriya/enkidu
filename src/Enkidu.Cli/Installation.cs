namespace Enkidu.Cli;

/// <summary>What the CLI needs to know about this install. The executable supplies it, since the CLI reads no files.</summary>
/// <param name="ReadEndpoint">Reads where the service is configured to listen and the token, as they are now.</param>
/// <param name="ServiceEnvironment">Variables that make a service started from here serve this same install.</param>
/// <param name="LogDirectory">Where the service writes its logs.</param>
public sealed record Installation(
    Func<ServiceEndpoint> ReadEndpoint,
    IReadOnlyDictionary<string, string> ServiceEnvironment,
    string LogDirectory);
