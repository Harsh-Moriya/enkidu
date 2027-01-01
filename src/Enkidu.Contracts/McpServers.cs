namespace Enkidu.Contracts;

/// <summary>Whether an MCP server is running.</summary>
public static class McpStates
{
    /// <summary>It is started when a chat first needs it, and the user is asked then.</summary>
    public const string NotStarted = "not started";

    public const string Running = "running";

    /// <summary>It was started and could not be, or it stopped.</summary>
    public const string Failed = "failed";
}

/// <summary>How an MCP server is reached.</summary>
public static class McpKinds
{
    /// <summary>A program Enkidu starts.</summary>
    public const string Local = "local";

    /// <summary>A server at an address.</summary>
    public const string Remote = "remote";

    /// <summary>One that comes with an account signed in to, and is in no file.</summary>
    public const string Account = "account";
}

/// <summary>An MCP server the user connected.</summary>
/// <param name="Name">What the model calls the server.</param>
/// <param name="Space">The space whose file names it; null for a server that works everywhere.</param>
/// <param name="Kind">Whether Enkidu starts it (<c>local</c>) or calls it at an address (<c>remote</c>).</param>
/// <param name="State">One of <see cref="McpStates"/>.</param>
/// <param name="Tools">How many tools it has, once it has been started.</param>
/// <param name="Error">Why it could not be started, when it could not.</param>
public sealed record McpServerInfo(
    string Name, string Description, string? Space, string Kind, string State, int? Tools, string? Error);

/// <summary>An entry of an <c>mcp.yaml</c> that was left out, and why.</summary>
/// <param name="Source">The file, and the server's name when it is one server that is wrong.</param>
public sealed record McpProblemInfo(string Source, string Reason);

public sealed record McpServerList(IReadOnlyList<McpServerInfo> Items, IReadOnlyList<McpProblemInfo> Problems);

/// <summary>An MCP server as its entry in <c>mcp.yaml</c> writes it. A header or variable may name a secret as <c>${NAME}</c>.</summary>
public sealed record McpServerEntry(
    string? Description = null,
    string? Command = null,
    IReadOnlyList<string>? Args = null,
    IReadOnlyDictionary<string, string>? Env = null,
    string? Url = null,
    IReadOnlyDictionary<string, string>? Headers = null,
    int? TimeoutSeconds = null,
    IReadOnlyList<string>? Folders = null,
    bool? Network = null,
    bool? SignIn = null);

/// <summary>A secret something names, and whether <c>secrets.env</c> holds it. Its value is never sent.</summary>
public sealed record SecretState(string Name, bool Set);

/// <param name="SignIn">One of <see cref="SignInStates"/> for a server that can be signed in to, else null.</param>
public sealed record McpServerDetails(McpServerEntry Entry, IReadOnlyList<SecretState> Secrets, string? SignIn = null);

/// <param name="Secrets">Values to store in <c>secrets.env</c>, for names the entry uses. One left out stays as it is.</param>
/// <param name="Create">Refuses to replace a server that has the name already.</param>
public sealed record SaveMcpServerRequest(McpServerEntry Entry, IReadOnlyDictionary<string, string>? Secrets = null, bool Create = false);

/// <summary>What connecting once, to see that a server works, gave.</summary>
public sealed record McpTryResult(IReadOnlyList<string> Tools, string? Error);
