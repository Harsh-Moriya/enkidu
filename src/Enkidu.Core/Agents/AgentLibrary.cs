using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Spaces;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Enkidu.Core.Agents;

/// <param name="Id">The permanent id kept in the file; empty for the built-in lead agent, which has no file.</param>
/// <param name="Tools">The tools offered besides <c>load_skill</c>; null offers them all.</param>
/// <param name="Body">The agent's own instructions: what follows the front matter. May be empty.</param>
/// <param name="Space">The name of the space the agent belongs to; null for one that works everywhere.</param>
/// <param name="DelegatesTo">The agents it may hand work to; null leaves the lead agent every one and any other none.</param>
/// <param name="DelegatesToSpaces">The spaces it may hand work to, in the same way.</param>
/// <param name="Knowledge">The top-level knowledge folders and documents it may read; null for all, and empty for none.</param>
public sealed record AgentDefinition(
    Guid Id,
    string Name,
    string Description,
    string? Model,
    string? Reasoning,
    IReadOnlyList<string>? Tools,
    string Body,
    string? Space = null,
    IReadOnlyList<string>? DelegatesTo = null,
    IReadOnlyList<string>? DelegatesToSpaces = null,
    IReadOnlyList<string>? Knowledge = null)
{
    /// <summary>The lead agent's name, and the name of its folder.</summary>
    public const string OrchestratorName = "enkidu";

    /// <summary>What stands in for the lead agent when its file is missing or cannot be used.</summary>
    internal static AgentDefinition BuiltIn { get; } = new(
        Guid.Empty, OrchestratorName, "The lead agent, used when a chat names no other agent.", null, null, null, "");

    public bool IsOrchestrator => Name == OrchestratorName && Space is null;

    /// <summary>The name that tells the agent apart from outside its space: <c>space:name</c>.</summary>
    public string QualifiedName => Space is null ? Name : $"{Space}:{Name}";
}

/// <param name="Agents">The usable agents: the lead agent first, then the others by name.</param>
/// <param name="Problems">The folders left out, by name.</param>
public sealed record AgentScan(IReadOnlyList<AgentDefinition> Agents, IReadOnlyList<AgentProblem> Problems);

/// <summary>
/// The agents in the home folder and its spaces: <c>agents/&lt;name&gt;/AGENT.md</c>, a front matter block and then the
/// agent's own instructions. Other front matter fields are ignored. Each file keeps a permanent <c>id</c>, which Enkidu
/// adds to it when it is missing, so that a conversation stays with its agent when the folder is renamed.
/// </summary>
public static class AgentLibrary
{
    public const string FileName = "AGENT.md";

    private const int LongestDescription = 1024;

    // Adding an id rewrites a file, which two scans at once must not both do.
    private static readonly Lock Scanning = new();

    /// <summary>
    /// Reads the agents afresh, so that an edit applies to the next message: every agent, the lead agent first, then
    /// those that work everywhere and then each space's.
    /// </summary>
    public static AgentScan ScanAll(EnkiduPaths paths, bool writeIds = true)
    {
        lock (Scanning)
        {
            var found = new List<AgentDefinition>();
            var problems = new List<AgentProblem>();
            ReadFolder(paths, space: null, writeIds, found, problems);
            foreach (var space in SpaceLibrary.Scan(paths, writeIds).Spaces)
            {
                ReadFolder(paths, space.Name, writeIds, found, problems);
            }

            found = FrontMatter.WithUniqueIds(
                found, agent => agent.Id, agent => agent.QualifiedName, FileName, (folder, reason) => problems.Add(new AgentProblem(folder, reason)));
            var lead = found.FirstOrDefault(agent => agent.IsOrchestrator) ?? AgentDefinition.BuiltIn;
            return new AgentScan([lead, .. found.Where(agent => !agent.IsOrchestrator)], problems);
        }
    }

    /// <summary>
    /// The agents a chat can be had with, the lead agent first and the others by name: those that work everywhere and,
    /// inside a space, that space's, which take the place of one with the same name.
    /// </summary>
    /// <param name="space">The space's name; null outside every space.</param>
    public static AgentScan Scan(EnkiduPaths paths, string? space = null)
    {
        var all = ScanAll(paths);
        var own = all.Agents.Where(agent => space is not null && agent.Space == space).ToList();
        var everywhere = all.Agents.Where(agent => agent.Space is null && own.All(mine => mine.Name != agent.Name));
        return new AgentScan(
            [.. everywhere.Concat(own).OrderBy(agent => !agent.IsOrchestrator).ThenBy(agent => agent.Name, StringComparer.Ordinal)],
            [.. all.Problems.Where(problem => !problem.Folder.Contains(':') || (space is not null && problem.Folder.StartsWith($"{space}:", StringComparison.Ordinal)))]);
    }

    /// <summary>
    /// The agent a conversation records. The lead agent when it records none, and when its agent can no longer be found,
    /// so that a chat whose agent was removed goes on. A chat keeps its agent even when its space has since been given
    /// one of the same name.
    /// </summary>
    /// <param name="space">The name of the conversation's space; null when it is in none.</param>
    public static AgentDefinition Resolve(EnkiduPaths paths, Guid? id, string? space = null)
    {
        var agents = ScanAll(paths).Agents;
        return (id is { } wanted
            ? agents.FirstOrDefault(agent => agent.Id == wanted && (agent.Space is null || agent.Space == space))
            : null) ?? agents[0];
    }

    /// <summary>Why a file with this text would be left out; null when it would be read.</summary>
    internal static string? Problem(string? space, string name, string text) => Load(space, name, text, out _).Problem;

    /// <summary>The front matter of a new lead agent's file.</summary>
    internal static string OrchestratorTemplate() =>
        $"""
        ---
        id: {Guid.CreateVersion7()}
        name: {AgentDefinition.OrchestratorName}
        description: The lead agent, used when a chat names no other agent.
        ---

        """;

    private static void ReadFolder(EnkiduPaths paths, string? space, bool writeIds, List<AgentDefinition> found, List<AgentProblem> problems)
    {
        var directory = paths.AgentsDirectoryOf(space);
        if (!Directory.Exists(directory))
        {
            return;
        }

        foreach (var folder in Directory.EnumerateDirectories(directory).Order(StringComparer.Ordinal))
        {
            var file = Path.Combine(folder, FileName);
            if (File.Exists(file))
            {
                Read(space, Path.GetFileName(folder), file, writeIds, found, problems);
            }
        }
    }

    private static void Read(string? space, string name, string file, bool writeIds, List<AgentDefinition> found, List<AgentProblem> problems)
    {
        var folder = space is null ? name : $"{space}:{name}";
        try
        {
            var text = SharedFile.ReadAllText(file);
            var (agent, reason) = Load(space, name, text, out var addId);
            if (agent is null)
            {
                problems.Add(new AgentProblem(folder, reason!));
                return;
            }

            if (addId && writeIds)
            {
                File.WriteAllText(file, FrontMatter.WithId(text, agent.Id));
            }

            found.Add(agent);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            problems.Add(new AgentProblem(folder, $"{FileName} could not be read or given an id: {exception.Message}"));
        }
    }

    // The agent, or what is wrong with the file. An id that is missing is made new.
    private static (AgentDefinition? Agent, string? Problem) Load(string? space, string name, string text, out bool addId)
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
            return (null, $"The front matter is not valid YAML: {YamlFile.Problem<AgentFront>(exception, parts.Front, UnderscoredNamingConvention.Instance)}");
        }

        if (Check(name, front) is { } problem)
        {
            return (null, problem);
        }

        if (space is not null && name == AgentDefinition.OrchestratorName)
        {
            return (null, $"A space cannot have an agent named {AgentDefinition.OrchestratorName}. Give it another name, and name it with lead: in {SpaceLibrary.FileName}.");
        }

        if (FrontMatter.Identify(front!.Id) is not { } identity)
        {
            return (null, $"The id \"{front.Id}\" is not a GUID. Remove it and Enkidu adds one.");
        }

        if (!TryReadKnowledge(front.Knowledge, out var knowledge))
        {
            return (null, "knowledge must be none, or a list of the names of knowledge folders and documents.");
        }

        addId = identity.IsNew;
        return (new AgentDefinition(
            identity.Id, name, FrontMatter.OneLine(front.Description!), front.Model, front.Reasoning, Names(front.Tools), parts.Body, space,
            Names(front.DelegatesTo), Names(front.DelegatesToSpaces), knowledge), null);
    }

    // A missing key is all; "none" or an empty list is nothing. False when the key says neither.
    private static bool TryReadKnowledge(object? written, out IReadOnlyList<string>? names)
    {
        names = written switch
        {
            string text when text.Trim() == "none" => [],
            List<object> { Count: 0 } => [],
            List<object> listed when listed.All(entry => entry is string name && FrontMatter.IsName(name.Trim())) =>
                [.. listed.Select(entry => ((string)entry).Trim())],
            _ => null,
        };
        return written is null || names is not null;
    }

    private static string[]? Names(List<string>? listed) => listed?.Select(name => name.Trim()).ToArray();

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

        (string Field, List<string>? Listed)[] lists =
            [("tools", front.Tools), ("delegates_to", front.DelegatesTo), ("delegates_to_spaces", front.DelegatesToSpaces)];
        var gap = lists.FirstOrDefault(list => list.Listed?.Any(string.IsNullOrWhiteSpace) == true).Field;
        return gap is null ? null : $"The {gap} list holds an empty name.";
    }

    private sealed class AgentFront
    {
        public string? Id { get; set; }

        public string? Name { get; set; }

        public string? Description { get; set; }

        public string? Model { get; set; }

        public string? Reasoning { get; set; }

        public List<string>? Tools { get; set; }

        public List<string>? DelegatesTo { get; set; }

        public List<string>? DelegatesToSpaces { get; set; }

        // A word or a list, so it is read as what the YAML holds.
        public object? Knowledge { get; set; }
    }
}
