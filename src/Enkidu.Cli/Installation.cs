namespace Enkidu.Cli;

/// <summary>What the CLI needs to know about this install. The executable supplies it, since the CLI reads no files.</summary>
/// <param name="ReadEndpoint">Reads where the service is configured to listen and the token, as they are now.</param>
/// <param name="ServiceEnvironment">Variables that make a service started from here serve this same install.</param>
/// <param name="LogDirectory">Where the service writes its logs.</param>
/// <param name="Remote">Another computer whose service is used in place of one on this computer; null for this one.</param>
public sealed record Installation(
    Func<ServiceEndpoint> ReadEndpoint,
    IReadOnlyDictionary<string, string> ServiceEnvironment,
    string LogDirectory,
    RemoteTarget? Remote = null);

/// <summary>A service on another computer, reached over ssh.</summary>
/// <param name="Destination">What ssh is given to name the computer: a host, user@host, or a name from its config file.</param>
/// <param name="Program">How the other computer is told to run enkidu: its name if it is on the path there, else where it is.</param>
public sealed record RemoteTarget(string Destination, string Program);
