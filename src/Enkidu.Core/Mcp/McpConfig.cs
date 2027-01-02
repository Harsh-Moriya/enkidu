using System.Text.RegularExpressions;
using Enkidu.Core.Accounts;
using Enkidu.Core.CustomTools;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Mcp;

/// <summary>An MCP server the user connected, as <c>mcp.yaml</c> describes it: a program Enkidu starts, or an address it calls.</summary>
/// <param name="Name">What the model calls the server, and the front of the names of its tools.</param>
/// <param name="Description">What the model is told the server is for; empty when the file says nothing.</param>
/// <param name="Command">The program to start; null for a server at an address.</param>
/// <param name="Arguments">The arguments of the program, as written.</param>
/// <param name="Environment">The variables the program is given, each value as written: it may name secrets as <c>${NAME}</c>.</param>
/// <param name="Url">The address of a server that is not started here.</param>
/// <param name="Headers">The headers sent with each request, each value as written: it may name secrets as <c>${NAME}</c>.</param>
/// <param name="TimeoutSeconds">How long a call may take.</param>
/// <param name="Space">The name of the space whose file it is; null for one that works everywhere.</param>
/// <param name="Network">Whether the program, confined, may reach the network.</param>
/// <param name="Folders">The folders the program, confined, may change, as full paths; it starts in the first.</param>
/// <param name="SignIn">Whether it is a browser for signing in to sites: each chat and task run has a copy of its own.</param>
/// <param name="StartIn">
/// Where its program starts, unconfined, which is where a file it saves by name lands: the first of its folders, else the
/// one --output-dir names in full, else its own under mcp. Null for a server at an address.
/// </param>
/// <param name="Account">
/// The account whose sign-in the server is called with, for one that comes with it and is in no file; null for one of
/// <c>mcp.yaml</c>.
/// </param>
public sealed record McpServerDefinition(
    string Name,
    string Description,
    string? Command,
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> Environment,
    Uri? Url,
    IReadOnlyDictionary<string, string> Headers,
    int TimeoutSeconds,
    string? Space = null,
    bool Network = false,
    IReadOnlyList<string>? Folders = null,
    bool SignIn = false,
    string? StartIn = null,
    string? Account = null)
{
    public bool IsLocal => Command is not null;

    /// <summary>The folder a program is told by --output-dir to write its own files in; null when it is told none.</summary>
    public string? OutputDirectory => McpConfig.OutputOf(Arguments);
}

/// <param name="Source">The file, from the home folder, and the server's name when it is one server that is wrong.</param>
/// <param name="Reason">What is wrong with it.</param>
public sealed record McpProblem(string Source, string Reason);

/// <param name="Servers">The usable servers, by name.</param>
/// <param name="Problems">What was left out.</param>
public sealed record McpScan(IReadOnlyList<McpServerDefinition> Servers, IReadOnlyList<McpProblem> Problems);

/// <summary>
/// The MCP servers in <c>mcp.yaml</c> of the home folder and its spaces:
/// <c>servers:</c>, then a name for each, with either <c>command</c> (and <c>args</c>, <c>env</c>, <c>folders</c>, <c>network</c>, <c>sign_in</c>)
/// or <c>url</c> (and <c>headers</c>),
/// and optionally <c>description</c> and <c>timeout_seconds</c>.
/// </summary>
public static partial class McpConfig
{
    /// <summary>Between a server's name and the tool's, as in <c>github__list_issues</c>.</summary>
    public const string Separator = "__";

    public const int DefaultSeconds = 60;

    public const int LongestSeconds = 600;

    // No underscore, so that the first double one in a tool's name always ends the server's.
    private const int LongestName = 24;

    private const int LongestDescription = 200;

    /// <summary>Reads the file afresh, so that an edit applies to the next message: servers that work everywhere and, inside a space, that space's.</summary>
    /// <param name="space">The space's name; null outside every space. A space's server takes the place of one with the same name.</param>
    public static McpScan Scan(EnkiduPaths paths, string? space)
    {
        var servers = new Dictionary<string, McpServerDefinition>(StringComparer.Ordinal);
        var problems = new List<McpProblem>();
        ReadFile(paths, null, servers, problems);
        if (space is not null)
        {
            ReadFile(paths, space, servers, problems);
        }

        // One of the user's own with the same name takes its place.
        foreach (var server in OfAccounts(paths))
        {
            servers.TryAdd(server.Name, server);
        }

        return new McpScan([.. servers.Values], problems);
    }

    /// <summary>Every server there is, those of each space as well, for listing them.</summary>
    public static McpScan ScanAll(EnkiduPaths paths, bool ofAccounts = true)
    {
        var servers = new List<McpServerDefinition>();
        var problems = new List<McpProblem>();
        foreach (var space in new string?[] { null }.Concat(Spaces(paths)))
        {
            var found = new Dictionary<string, McpServerDefinition>(StringComparer.Ordinal);
            ReadFile(paths, space, found, problems);
            servers.AddRange(found.Values);
        }

        if (ofAccounts)
        {
            servers.AddRange(OfAccounts(paths).Where(own => !servers.Any(server => server.Space is null && server.Name == own.Name)));
        }

        return new McpScan(servers, problems);
    }

    // The servers of the parts of a connected account that are switched on. Where they are is the account's to say.
    private static IEnumerable<McpServerDefinition> OfAccounts(EnkiduPaths paths)
    {
        var kept = new AccountStore(paths);
        return new[] { Google.Key, MicrosoftAccount.Key }
            .SelectMany(account => kept.Find(account)?.Services is { } on ? AccountService.Of(account).Where(service => on.Contains(service.Id)) : [])
            .Select(service => new McpServerDefinition(
                service.Server, service.Description, Command: null, [], new Dictionary<string, string>(), Url: null,
                new Dictionary<string, string>(), TimeoutSeconds: DefaultSeconds, Account: service.Account));
    }

    /// <summary>The names of the servers there are, anywhere, each as <c>name__*</c>, which is how an agent is given a server.</summary>
    public static IReadOnlyList<string> AgentNames(EnkiduPaths paths) =>
        [.. ScanAll(paths).Servers.Select(server => $"{server.Name}{Separator}*").Distinct(StringComparer.Ordinal)];

    /// <summary>Says whether a server may have the name: lowercase letters, digits and hyphens, starting with a letter.</summary>
    internal static bool IsName(string name) => name.Length <= LongestName && ServerName().IsMatch(name);

    /// <summary>What the last <c>--output-dir</c> says, given as the next argument or after an equals sign.</summary>
    internal static string? OutputOf(IReadOnlyList<string> arguments)
    {
        const string Flag = "--output-dir";
        for (var i = arguments.Count - 1; i >= 0; i--)
        {
            if (arguments[i] == Flag)
            {
                return i + 1 < arguments.Count ? arguments[i + 1] : null;
            }

            if (arguments[i].StartsWith($"{Flag}=", StringComparison.Ordinal))
            {
                return arguments[i][(Flag.Length + 1)..];
            }
        }

        return null;
    }

    /// <summary>The value with each <c>${NAME}</c> replaced by the secret of that name.</summary>
    /// <exception cref="ToolException">A secret is not set.</exception>
    internal static string Expand(string value, Secrets secrets) =>
        Reference().Replace(value, match => secrets.FromFile(match.Groups[1].Value)
            ?? throw new ToolException(
                $"needs the secret {match.Groups[1].Value}, which is not set. Add a line {match.Groups[1].Value}=<value> to secrets.env."));

    private static IEnumerable<string> Spaces(EnkiduPaths paths) =>
        Directory.Exists(paths.SpacesDirectory)
            ? Directory.EnumerateDirectories(paths.SpacesDirectory).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal)
            : [];

    private static void ReadFile(
        EnkiduPaths paths, string? space, Dictionary<string, McpServerDefinition> servers, List<McpProblem> problems)
    {
        var file = paths.McpFileOf(space);
        var shown = Path.GetRelativePath(paths.Home, file).Replace('\\', '/');
        McpDocument? document;
        try
        {
            document = YamlFile.Read<McpDocument>(file);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            problems.Add(new McpProblem(shown, exception.Message));
            return;
        }

        foreach (var (name, entry) in document?.Servers ?? [])
        {
            var (server, reason) = Load(paths, name, entry, space);
            if (reason is not null)
            {
                problems.Add(new McpProblem($"{shown}: {name}", reason));
            }
            else
            {
                servers[name] = server!;
            }
        }
    }

    private static (McpServerDefinition? Server, string? Problem) Load(EnkiduPaths paths, string name, McpEntry? entry, string? space)
    {
        if (!IsName(name))
        {
            return (null, $"A server's name starts with a lowercase letter, then has lowercase letters, digits and hyphens, at most {LongestName} characters.");
        }

        if (entry is null)
        {
            return (null, "It has no fields. It needs a command or a url.");
        }

        var description = FrontMatter.OneLine(entry.Description ?? "");
        if (description.Length > LongestDescription)
        {
            return (null, $"The description is longer than {LongestDescription} characters.");
        }

        var seconds = entry.TimeoutSeconds ?? DefaultSeconds;
        if (seconds is < 1 or > LongestSeconds)
        {
            return (null, $"timeout_seconds must be from 1 to {LongestSeconds}.");
        }

        var problem = (entry.Command, entry.Url) switch
        {
            (null, null) => "It needs a command, to start a program, or a url, to call a server that is running.",
            (not null, not null) => "It has both a command and a url. A server is one or the other.",
            (not null, null) => LocalProblem(entry),
            _ => RemoteProblem(entry),
        };
        return problem is not null
            ? (null, problem)
            : (new McpServerDefinition(
                name,
                description,
                entry.Command,
                entry.Args ?? [],
                entry.Env ?? [],
                entry.Url is { } url ? new Uri(url) : null,
                entry.Headers ?? [],
                seconds,
                space,
                entry.Network == true,
                entry.Folders ?? [],
                entry.SignIn == true,
                entry.Command is null ? null : StartOf(paths, name, entry, space)), null);
    }

    // A relative --output-dir is relative to where the program starts, so it cannot say where that is.
    private static string StartOf(EnkiduPaths paths, string name, McpEntry entry, string? space) =>
        entry.Folders?.FirstOrDefault()
        ?? (OutputOf(entry.Args ?? []) is { } output && Path.IsPathFullyQualified(output) ? output : null)
        ?? paths.McpDirectoryOf(space, name);

    private static string? LocalProblem(McpEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Command) || entry.Command.Contains('\0'))
        {
            return "command must be the name of a program.";
        }

        if (entry.Args?.Any(argument => argument.Contains('\0')) == true)
        {
            return "args must be text.";
        }

        if (entry.Headers is not null)
        {
            return "headers belong to a server with a url. A program is given env.";
        }

        if (entry.Folders?.Any(folder => folder.Contains('\0') || !Path.IsPathFullyQualified(folder)) == true)
        {
            return "folders must be full paths.";
        }

        // Playwright otherwise keeps one profile on disk, which holds its sign-ins and which only one copy can use.
        if (entry.SignIn == true && entry.Args?.Contains("--isolated") != true)
        {
            return "A server with sign_in needs --isolated in args, so that each chat has a browser of its own and no sign-in is saved to disk.";
        }

        // What the browser logs may repeat a password, which is blanked in the folder it writes to.
        if (entry.SignIn == true && (OutputOf(entry.Args ?? []) is not { } output || !Path.IsPathFullyQualified(output)))
        {
            return "A server with sign_in needs --output-dir with a full path in args, so that a password the browser logs can be blanked.";
        }

        // A secret in an argument would show in the list of running programs.
        if (entry.Args?.Any(argument => Reference().IsMatch(argument)) == true)
        {
            return "args cannot name a secret, as anyone could read it in the list of running programs. Give it as an env value.";
        }

        return Values(entry.Env, "env", EnvironmentName());
    }

    private static string? RemoteProblem(McpEntry entry)
    {
        if (!Uri.TryCreate(entry.Url, UriKind.Absolute, out var url)
            || !(url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && url.IsLoopback)))
        {
            return "url must be an https address, or an http one on this computer.";
        }

        if (url.UserInfo.Length > 0)
        {
            return "url cannot hold a name and password. Give a key as a header value.";
        }

        if (entry.Args is not null || entry.Env is not null)
        {
            return "args and env belong to a server with a command. A server at an address is given headers.";
        }

        if (entry.Folders is not null || entry.Network is not null || entry.SignIn is not null)
        {
            return "folders, network and sign_in belong to a server with a command, which they confine. A server at an address is not run here.";
        }

        return Values(entry.Headers, "headers", HeaderName());
    }

    private static string? Values(Dictionary<string, string>? values, string field, Regex name)
    {
        foreach (var (key, value) in values ?? [])
        {
            if (!name.IsMatch(key))
            {
                return $"{field} has {key}, which is not a valid name.";
            }

            if (value is null || value.Any(c => c is '\r' or '\n' or '\0'))
            {
                return $"{field}.{key} must be text on one line.";
            }

            foreach (Match match in Reference().Matches(value))
            {
                if (!CustomToolLibrary.IsSecretName(match.Groups[1].Value))
                {
                    return $"{field}.{key} names {match.Groups[1].Value}, which is not a name for a secret, or is one of Enkidu's own.";
                }
            }
        }

        return null;
    }

    [GeneratedRegex(@"^[a-z][a-z0-9-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex ServerName();

    [GeneratedRegex(@"\$\{([A-Za-z_][A-Za-z0-9_]*)\}", RegexOptions.CultureInvariant)]
    private static partial Regex Reference();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex EnvironmentName();

    [GeneratedRegex(@"^[A-Za-z0-9-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex HeaderName();

    internal sealed class McpDocument
    {
        public Dictionary<string, McpEntry?>? Servers { get; set; }
    }

    internal sealed class McpEntry
    {
        public string? Description { get; set; }

        public string? Command { get; set; }

        public List<string>? Args { get; set; }

        public Dictionary<string, string>? Env { get; set; }

        public string? Url { get; set; }

        public Dictionary<string, string>? Headers { get; set; }

        public int? TimeoutSeconds { get; set; }

        public List<string>? Folders { get; set; }

        public bool? Network { get; set; }

        public bool? SignIn { get; set; }
    }
}
