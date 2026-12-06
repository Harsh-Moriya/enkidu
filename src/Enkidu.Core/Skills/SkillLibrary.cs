using Enkidu.Contracts;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Enkidu.Core.Skills;

/// <param name="Folder">The skill's own folder, as a full path.</param>
/// <param name="Body">The instructions: what follows the front matter.</param>
public sealed record Skill(string Name, string Description, string Folder, string Body);

/// <param name="Skills">The usable skills, by name.</param>
/// <param name="Problems">The folders left out, by name.</param>
public sealed record SkillScan(IReadOnlyList<Skill> Skills, IReadOnlyList<SkillProblem> Problems);

/// <summary>
/// The skills in the home folder: <c>skills/&lt;name&gt;/SKILL.md</c>, a front matter block holding <c>name</c> and
/// <c>description</c> and then the instructions. Other front matter fields, such as those other tools add, are ignored.
/// </summary>
public static class SkillLibrary
{
    public const string FileName = "SKILL.md";

    private const int LongestDescription = 1024;

    /// <summary>Reads the skills afresh, so that an edit applies to the next message. A folder without a <c>SKILL.md</c> is not a skill and is left alone.</summary>
    public static SkillScan Scan(EnkiduPaths paths)
    {
        var skills = new List<Skill>();
        var problems = new List<SkillProblem>();
        if (!Directory.Exists(paths.SkillsDirectory))
        {
            return new SkillScan(skills, problems);
        }

        foreach (var folder in Directory.EnumerateDirectories(paths.SkillsDirectory).Order(StringComparer.Ordinal))
        {
            var file = Path.Combine(folder, FileName);
            var name = Path.GetFileName(folder);
            if (!File.Exists(file))
            {
                continue;
            }

            try
            {
                var (skill, reason) = Load(name, folder, SharedFile.ReadAllText(file));
                if (skill is null)
                {
                    problems.Add(new SkillProblem(name, reason!));
                }
                else
                {
                    skills.Add(skill);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                problems.Add(new SkillProblem(name, $"{FileName} could not be read: {exception.Message}"));
            }
        }

        return new SkillScan(skills, problems);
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
            return (null, $"The front matter is not valid YAML: {(exception.InnerException ?? exception).Message}");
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

    private sealed class SkillFront
    {
        public string? Name { get; set; }

        public string? Description { get; set; }
    }
}
