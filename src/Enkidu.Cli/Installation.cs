namespace Enkidu.Cli;

/// <summary>What the CLI needs to know about this install. The executable supplies it, since the CLI reads no files.</summary>
/// <param name="ReadEndpoint">Reads where the service is configured to listen and the token, as they are now.</param>
/// <param name="ServiceEnvironment">Variables that make a service started from here serve this same install.</param>
/// <param name="LogDirectory">Where the service writes its logs.</param>
/// <param name="Remote">Another computer whose service is used in place of one on this computer; null for this one.</param>
/// <param name="Home">This computer's home folder, links followed, which a service used from here has to serve.</param>
/// <param name="BrowserOn">Gives this computer's agent a browser; null where it cannot.</param>
/// <param name="Moving">What a move needs; null where it cannot be done.</param>
/// <param name="Examine">Says what is wrong with this computer's install; null where it cannot be examined.</param>
/// <param name="Restore">Puts a backup in place of this computer's home folder, as the executable does since the CLI reads no files; null where it cannot.</param>
public sealed record Installation(
    Func<ServiceEndpoint> ReadEndpoint,
    IReadOnlyDictionary<string, string> ServiceEnvironment,
    string LogDirectory,
    RemoteTarget? Remote = null,
    Func<RestoreRequest, RestoreOutcome>? Restore = null,
    string? Home = null,
    Func<BrowserOutcome>? BrowserOn = null,
    Moving? Moving = null,
    Func<IReadOnlyList<DoctorFinding>>? Examine = null);

/// <summary>Something <c>enkidu doctor</c> found, looked for by the executable since the CLI reads no files.</summary>
/// <param name="Broken">Whether something does not work until it is put right; else it is only a warning.</param>
public sealed record DoctorFinding(bool Broken, string Place, string Problem, string Remedy, DoctorRepair? Repair = null);

/// <summary>What can be done about a finding.</summary>
/// <param name="Change">The lines it takes out and puts in, shown before it is agreed to.</param>
public sealed record DoctorRepair(string Description, string? Change, Action Apply);

/// <summary>What a restore did.</summary>
/// <param name="SetAside">Where the home folder that was there before now is; null when there was none.</param>
public sealed record RestoreOutcome(
    string Home, int Files, string Version, DateTimeOffset CreatedAt, string? SetAside,
    bool FromAnotherSystem = false, IReadOnlyList<string>? Missing = null, IReadOnlyList<string>? Keys = null);

/// <summary>What <c>enkidu restore</c> was asked.</summary>
/// <param name="Replace">Move a home folder that holds data aside and restore into a fresh one.</param>
/// <param name="IfUnused">The same, but only for a home folder that holds no chats.</param>
/// <param name="Code">Asks for the code of a file that holds keys.</param>
public sealed record RestoreRequest(string Archive, bool Replace, bool IfUnused, Func<string> Code);

/// <summary>What <c>enkidu move</c> needs of this computer's folders, done by the executable since the CLI reads no files.</summary>
/// <param name="Refusal">Why the service does not start here, once moved; null when it may.</param>
/// <param name="Leave">Notes that it was moved.</param>
/// <param name="Cancel">Takes the note away.</param>
/// <param name="Write">Writes the move file to a path where nothing is, and returns its code.</param>
public sealed record Moving(Func<string?> Refusal, Action Leave, Action Cancel, Func<string, string> Write);

/// <summary>What giving the agent a browser did.</summary>
/// <param name="Server">Whether the browser was added to mcp.yaml.</param>
/// <param name="Rules">Whether rules for its tools were added to the policy.</param>
/// <param name="Installed">Whether the program the entry names is on the path.</param>
public sealed record BrowserOutcome(bool Server, bool Rules, bool Installed);

/// <summary>A service on another computer, reached over ssh.</summary>
/// <param name="Destination">What ssh is given to name the computer: a host, user@host, or a name from its config file.</param>
/// <param name="Program">How the other computer is told to run enkidu: its name if it is on the path there, else where it is.</param>
public sealed record RemoteTarget(string Destination, string Program);
