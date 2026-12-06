using System.Text.RegularExpressions;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Enkidu.Core.Agents;

/// <param name="Id">The permanent id kept in the file; empty for the built-in lead agent, which has no file.</param>
/// <param name="Tools">The tools offered besides <c>load_skill</c>; null offers them all.</param>
/// <param name="Body">The agent's own instructions: what follows the front matter. May be empty.</param>
public sealed record AgentDefinition(
    Guid Id,
    string Name,
    string Description,
    string? Model,
    string? Reasoning,
    IReadOnlyList<string>? Tools,
    string Body)
{
    /// <summary>The lead agent's name, and the name of its folder.</summary>
    public const string OrchestratorName = "enkidu";

    /// <summary>What stands in for the lead agent when its file is missing or cannot be used.</summary>
    internal static AgentDefinition BuiltIn { get; } = new(
        Guid.Empty, OrchestratorName, "The lead agent, used when a chat names no other agent.", null, null, null, "");

    public bool IsOrchestrator => Name == OrchestratorName;
}

/// <param name="Agents">The usable agents: the lead agent first, then the others by name.</param>
/// <param name="Problems">The folders left out, by name.</param>
public sealed record AgentScan(IReadOnlyList<AgentDefinition> Agents, IReadOnlyList<AgentProblem> Problems);

/// <summary>
/// The agents in the home folder: <c>agents/&lt;name&gt;/AGENT.md</c>, a front matter block and then the agent's own
/// instructions. Other front matter fields are ignored. Each file keeps a permanent <c>id</c>, which Enkidu adds to it
/// when it is missing, so that a conversation stays with its agent when the folder is renamed.
/// </summary>
public static partial class AgentLibrary
{
    public const string FileName = "AGENT.md";

    private const int LongestDescription = 1024;

    // Adding an id rewrites a file, which two scans at once must not both do.
    private static readonly Lock Scanning = new();

    /// <summary>Reads the agents afresh, so that an edit applies to the next message. The lead agent is always listed.</summary>
    public static AgentScan Scan(EnkiduPaths paths)
    {
        lock (Scanning)
        {
            var found = new List<AgentDefinition>();
            var problems = new List<AgentProblem>();
            if (Directory.Exists(paths.AgentsDirectory))
            {
                foreach (var folder in Directory.EnumerateDirectories(paths.AgentsDirectory).Order(StringComparer.Ordinal))
                {
                    var file = Path.Combine(folder, FileName);
                    if (File.Exists(file))
                    {
                        Read(Path.GetFileName(folder), file, found, problems);
                    }
                }
            }

            var lead = found.FirstOrDefault(agent => agent.IsOrchestrator) ?? AgentDefinition.BuiltIn;
            return new AgentScan([lead, .. found.Where(agent => !agent.IsOrchestrator)], problems);
        }
    }

    /// <summary>
    /// The agent a conversation records. The lead agent when it records none, and when its agent can no longer be found,
    /// so that a chat whose agent was removed goes on.
    /// </summary>
    public static AgentDefinition Resolve(EnkiduPaths paths, Guid? id)
    {
        var agents = Scan(paths).Agents;
        return (id is { } wanted ? agents.FirstOrDefault(agent => agent.Id == wanted) : null) ?? agents[0];
    }

    /// <summary>The front matter of a new lead agent's file.</summary>
    internal static string OrchestratorTemplate() =>
        $"""
        ---
        id: {Guid.CreateVersion7()}
        name: {AgentDefinition.OrchestratorName}
        description: The lead agent, used when a chat names no other agent.
        ---

        """;

    private static void Read(string name, string file, List<AgentDefinition> found, List<AgentProblem> problems)
    {
        try
        {
            var text = SharedFile.ReadAllText(file);
            var (agent, reason) = Load(name, text, found, out var addId);
            if (agent is null)
            {
                problems.Add(new AgentProblem(name, reason!));
                return;
            }

            if (addId)
            {
                File.WriteAllText(file, WithId(text, agent.Id));
            }

            found.Add(agent);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            problems.Add(new AgentProblem(name, $"{FileName} could not be read or given an id: {exception.Message}"));
        }
    }

    // The agent, or what is wrong with the file. An id that is missing, or that an earlier agent already has, is made new.
    private static (AgentDefinition? Agent, string? Problem) Load(
        string name, string text, List<AgentDefinition> earlier, out bool addId)
    {
        addId = false;
        if (FrontMatter.Split(text) is not { } parts)
        {
            return (null, $"{FileName} must start with a {FrontMatter.Fence} block holding name and description.");
        }

        AgentFront? front;
        try
        {
            front = new DeserializerBuilder().WithNamingConvention(UnderscoredNamingConvention.Instance).IgnoreUnmatchedProperties().Build()
                .Deserialize<AgentFront?>(parts.Front);
        }
        catch (YamlException exception)
        {
            return (null, $"The front matter is not valid YAML: {(exception.InnerException ?? exception).Message}");
        }

        if (Check(name, front) is { } problem)
        {
            return (null, problem);
        }

        Guid id;
        if (string.IsNullOrWhiteSpace(front!.Id))
        {
            id = Guid.CreateVersion7();
            addId = true;
        }
        else if (!Guid.TryParse(front.Id, out id))
        {
            return (null, $"The id \"{front.Id}\" is not a GUID. Remove it and Enkidu adds one.");
        }
        else if (earlier.Any(agent => agent.Id == id))
        {
            id = Guid.CreateVersion7();
            addId = true;
        }

        var tools = front.Tools?.Select(tool => tool.Trim()).ToArray();
        return (new AgentDefinition(
            id, name, FrontMatter.OneLine(front.Description!), front.Model, front.Reasoning, tools, parts.Body), null);
    }

    private static string? Check(string name, AgentFront? front)
    {
        if (string.IsNullOrWhiteSpace(front?.Name))
        {
            return "The front matter has no name.";
        }

        if (front.Name != name)
        {
            return $"The name \"{front.Name}\" must be the same as the folder's, \"{name}\".";
        }

        if (!FrontMatter.IsName(name))
        {
            return $"An agent's name has lowercase letters, digits and single hyphens only, and is at most {FrontMatter.LongestName} characters.";
        }

        if (string.IsNullOrWhiteSpace(front.Description))
        {
            return "The front matter has no description.";
        }

        if (FrontMatter.OneLine(front.Description).Length > LongestDescription)
        {
            return $"The description is longer than {LongestDescription} characters.";
        }

        if (front.Model is not null && !ModelRouter.TrySplit(front.Model, out _, out _))
        {
            return $"The model must be provider:model, not \"{front.Model}\".";
        }

        if (front.Reasoning is not null && !ReasoningLevels.All.Contains(front.Reasoning))
        {
            return $"The reasoning must be one of {string.Join(", ", ReasoningLevels.All)}, not \"{front.Reasoning}\".";
        }

        return front.Tools?.Any(string.IsNullOrWhiteSpace) == true ? "The tools list holds an empty name." : null;
    }

    // Only the id line is added or filled in. Everything else in the file stays as the user wrote it.
    private static string WithId(string text, Guid id)
    {
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.ReplaceLineEndings("\n").Split('\n').ToList();
        var end = lines.FindIndex(1, line => line.TrimEnd() == FrontMatter.Fence);
        var blank = lines.FindIndex(1, end - 1, line => BlankId().IsMatch(line));
        if (blank >= 0)
        {
            lines[blank] = $"id: {id}";
        }
        else
        {
            lines.Insert(1, $"id: {id}");
        }

        return string.Join(newline, lines);
    }

    [GeneratedRegex(@"^id\s*:\s*(""""|'')?\s*(#.*)?$")]
    private static partial Regex BlankId();

    private sealed class AgentFront
    {
        public string? Id { get; set; }

        public string? Name { get; set; }

        public string? Description { get; set; }

        public string? Model { get; set; }

        public string? Reasoning { get; set; }

        public List<string>? Tools { get; set; }
    }
}
