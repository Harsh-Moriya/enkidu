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
