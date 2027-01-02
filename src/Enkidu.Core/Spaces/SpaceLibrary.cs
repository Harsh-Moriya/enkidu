using Enkidu.Contracts;
using Enkidu.Core.Tools;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Enkidu.Core.Spaces;

/// <param name="Id">The permanent id kept in the file; what a conversation records.</param>
/// <param name="Name">The space's folder name.</param>
/// <param name="Description">What work belongs there, on one line.</param>
/// <param name="Lead">The name of the agent that answers a chat that names none; null for the lead agent.</param>
/// <param name="WorkingFolder">The folder the space's chats work in, as a full path; null leaves it to whoever starts the chat.</param>
/// <param name="Body">The space's instructions: what follows the front matter. May be empty.</param>
/// <param name="Sandbox">Whether its chats confine the programs they run; null leaves it to <c>config.yaml</c>.</param>
/// <param name="SandboxNetwork">Whether those programs may reach the network; null leaves it to <c>config.yaml</c>.</param>
public sealed record SpaceDefinition(
    Guid Id,
    string Name,
    string Description,
    string? Lead,
    string? WorkingFolder,
    string Body,
    SandboxMode? Sandbox = null,
    bool? SandboxNetwork = null);

/// <param name="Spaces">The usable spaces, by name.</param>
/// <param name="Problems">The folders left out, by name.</param>
public sealed record SpaceScan(IReadOnlyList<SpaceDefinition> Spaces, IReadOnlyList<SpaceProblem> Problems);

/// <summary>
/// The spaces in the home folder: <c>spaces/&lt;name&gt;/SPACE.md</c>, a front matter block and then the space's
/// instructions. Each file keeps a permanent <c>id</c>, which Enkidu adds to it when it is missing, so that a
/// conversation stays in its space when the folder is renamed.
/// </summary>
public static class SpaceLibrary
{
    public const string FileName = "SPACE.md";

    /// <summary>What <c>/space</c> takes to leave a space, so that no space may have it as its name.</summary>
    public const string ReservedName = "none";

    private const int LongestDescription = 1024;

    // Adding an id rewrites a file, which two scans at once must not both do.
    private static readonly Lock Scanning = new();

    /// <summary>Reads the spaces afresh, so that an edit applies to the next message. A folder without a <c>SPACE.md</c> is not a space.</summary>
    public static SpaceScan Scan(EnkiduPaths paths, bool writeIds = true)
    {
        lock (Scanning)
        {
            var found = new List<SpaceDefinition>();
            var problems = new List<SpaceProblem>();
            if (Directory.Exists(paths.SpacesDirectory))
            {
                foreach (var folder in Directory.EnumerateDirectories(paths.SpacesDirectory).Order(StringComparer.Ordinal))
                {
                    var file = Path.Combine(folder, FileName);
                    if (File.Exists(file))
                    {
                        Read(Path.GetFileName(folder), file, writeIds, found, problems);
                    }
                }
            }

            found = FrontMatter.WithUniqueIds(
                found, space => space.Id, space => space.Name, FileName, (folder, reason) => problems.Add(new SpaceProblem(folder, reason)));
            return new SpaceScan(found, problems);
        }
    }

    /// <summary>The space a conversation records; null when it records none, or its space can no longer be found.</summary>
    public static SpaceDefinition? Find(EnkiduPaths paths, Guid? id) =>
        id is { } wanted ? Scan(paths).Spaces.FirstOrDefault(space => space.Id == wanted) : null;

    /// <summary>Why a file with this text would be left out; null when it would be read.</summary>
    internal static string? Problem(string name, string text) => Load(name, text, out _).Problem;

    private static void Read(string name, string file, bool writeIds, List<SpaceDefinition> found, List<SpaceProblem> problems)
    {
        try
        {
            var text = SharedFile.ReadAllText(file);
            var (space, reason) = Load(name, text, out var addId);
            if (space is null)
            {
                problems.Add(new SpaceProblem(name, reason!));
                return;
            }

            if (addId && writeIds)
            {
                File.WriteAllText(file, FrontMatter.WithId(text, space.Id));
            }

            found.Add(space);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            problems.Add(new SpaceProblem(name, $"{FileName} could not be read or given an id: {exception.Message}"));
        }
    }

    // The space, or what is wrong with the file.
    private static (SpaceDefinition? Space, string? Problem) Load(string name, string text, out bool addId)
    {
        addId = false;
        if (FrontMatter.Split(text) is not { } parts)
        {
            return (null, $"{FileName} must start with a {FrontMatter.Fence} block holding name and description.");
        }

        SpaceFront? front;
        try
        {
            front = new DeserializerBuilder().WithNamingConvention(UnderscoredNamingConvention.Instance).IgnoreUnmatchedProperties().Build()
                .Deserialize<SpaceFront?>(parts.Front);
        }
        catch (YamlException exception)
        {
            return (null, $"The front matter is not valid YAML: {YamlFile.Problem<SpaceFront>(exception, parts.Front, UnderscoredNamingConvention.Instance)}");
        }

        if (Check(name, front) is { } problem)
        {
            return (null, problem);
        }

        if (FrontMatter.Identify(front!.Id) is not { } identity)
        {
            return (null, $"The id \"{front.Id}\" is not a GUID. Remove it and Enkidu adds one.");
        }

        addId = identity.IsNew;
        var lead = string.IsNullOrWhiteSpace(front.Lead) ? null : front.Lead.Trim();
        var folder = string.IsNullOrWhiteSpace(front.WorkingFolder) ? null : front.WorkingFolder.Trim();
        return (
            new SpaceDefinition(
                identity.Id, name, FrontMatter.OneLine(front.Description!), lead, folder, parts.Body, SandboxModes.Parse(front.Sandbox), front.SandboxNetwork),
            null);
    }

    private static string? Check(string name, SpaceFront? front)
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
            return $"A space's name has lowercase letters, digits and single hyphens only, and is at most {FrontMatter.LongestName} characters.";
        }

        if (name == ReservedName)
        {
            return $"A space cannot be named {ReservedName}.";
        }

        if (string.IsNullOrWhiteSpace(front.Description))
        {
            return "The front matter has no description.";
        }

        if (FrontMatter.OneLine(front.Description).Length > LongestDescription)
        {
            return $"The description is longer than {LongestDescription} characters.";
        }

        if (!string.IsNullOrWhiteSpace(front.WorkingFolder) && !Path.IsPathFullyQualified(front.WorkingFolder.Trim()))
        {
            return $"The working_folder must be a full path, not \"{front.WorkingFolder.Trim()}\".";
        }

        return front.Sandbox is null || SandboxModes.Parse(front.Sandbox) is not null
            ? null
            : $"sandbox must be {SandboxModes.Names}, not \"{front.Sandbox}\".";
    }

    private sealed class SpaceFront
    {
        public string? Id { get; set; }

        public string? Name { get; set; }

        public string? Description { get; set; }

        public string? Lead { get; set; }

        public string? WorkingFolder { get; set; }

        public string? Sandbox { get; set; }

        public bool? SandboxNetwork { get; set; }
    }
}
