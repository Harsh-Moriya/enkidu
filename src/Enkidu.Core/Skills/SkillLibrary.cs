using Enkidu.Contracts;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Enkidu.Core.Skills;

/// <param name="Folder">The skill's own folder, as a full path.</param>
/// <param name="Body">The instructions: what follows the front matter.</param>
/// <param name="Space">The name of the space the skill belongs to; null for one that works everywhere.</param>
public sealed record Skill(string Name, string Description, string Folder, string Body, string? Space = null);

/// <param name="Skills">The usable skills, by name.</param>
/// <param name="Problems">The folders left out, by name.</param>
public sealed record SkillScan(IReadOnlyList<Skill> Skills, IReadOnlyList<SkillProblem> Problems);

/// <summary>
/// The skills in the home folder and its spaces: <c>skills/&lt;name&gt;/SKILL.md</c>, a front matter block holding <c>name</c> and
/// <c>description</c> and then the instructions. Other front matter fields, such as those other tools add, are ignored.
/// </summary>
public static class SkillLibrary
{
    public const string FileName = "SKILL.md";

    private const int LongestDescription = 1024;

    /// <summary>
    /// Reads the skills afresh, so that an edit applies to the next message: those that work everywhere and, inside a
    /// space, that space's, which take the place of one with the same name. A folder without a <c>SKILL.md</c> is not a
    /// skill and is left alone.
    /// </summary>
    /// <param name="space">The space's name; null outside every space.</param>
    public static SkillScan Scan(EnkiduPaths paths, string? space = null)
    {
        var skills = new Dictionary<string, Skill>(StringComparer.Ordinal);
        var problems = new List<SkillProblem>();
        ReadFolder(paths, space: null, skills, problems);
        if (space is not null)
        {
            ReadFolder(paths, space, skills, problems);
        }

        return new SkillScan([.. skills.Values.OrderBy(skill => skill.Name, StringComparer.Ordinal)], problems);
    }

    private static void ReadFolder(EnkiduPaths paths, string? space, Dictionary<string, Skill> skills, List<SkillProblem> problems)
    {
        var directory = paths.SkillsDirectoryOf(space);
        if (!Directory.Exists(directory))
        {
            return;
        }

        foreach (var folder in Directory.EnumerateDirectories(directory).Order(StringComparer.Ordinal))
        {
            var file = Path.Combine(folder, FileName);
            var name = Path.GetFileName(folder);
            if (!File.Exists(file))
            {
                continue;
            }

            var shown = space is null ? name : $"{space}:{name}";
            try
            {
                var (skill, reason) = Load(name, folder, SharedFile.ReadAllText(file));
                if (skill is null)
                {
                    problems.Add(new SkillProblem(shown, reason!));
                }
                else
                {
                    skills[name] = skill with { Space = space };
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                problems.Add(new SkillProblem(shown, $"{FileName} could not be read: {exception.Message}"));
            }
        }
    }

    // The skill, or what is wrong with the file.
    private static (Skill? Skill, string? Problem) Load(string name, string folder, string text)
    {
        if (FrontMatter.Split(text) is not { } parts)
        {
            return (null, $"{FileName} must start with a {FrontMatter.Fence} block holding name and description.");
        }

        SkillFront? front;
        try
        {
            front = new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).IgnoreUnmatchedProperties().Build()
                .Deserialize<SkillFront?>(parts.Front);
        }
        catch (YamlException exception)
        {
            return (null, $"The front matter is not valid YAML: {YamlFile.Problem<SkillFront>(exception, parts.Front, CamelCaseNamingConvention.Instance)}");
        }

        if (string.IsNullOrWhiteSpace(front?.Name))
        {
            return (null, "The front matter has no name.");
        }

        if (front.Name != name)
        {
            return (null, $"The name \"{front.Name}\" must be the same as the folder's, \"{name}\".");
        }

        if (!FrontMatter.IsName(name))
        {
            return (null, $"A skill's name has lowercase letters, digits and single hyphens only, and is at most {FrontMatter.LongestName} characters.");
        }

        if (string.IsNullOrWhiteSpace(front.Description))
        {
            return (null, "The front matter has no description.");
        }

        var description = FrontMatter.OneLine(front.Description);
        if (description.Length > LongestDescription)
        {
            return (null, $"The description is longer than {LongestDescription} characters.");
        }

        return parts.Body.Length == 0
            ? (null, $"{FileName} holds no instructions after the front matter.")
            : (new Skill(name, description, folder, parts.Body), null);
    }

    /// <summary>What is wrong with a <c>SKILL.md</c> as it would be read back; null when it is fine.</summary>
    /// <param name="name">The name of the skill's folder.</param>
    public static string? Problem(string name, string text) => Load(name, "", text).Problem;

    private sealed class SkillFront
    {
        public string? Name { get; set; }

        public string? Description { get; set; }
    }
}
