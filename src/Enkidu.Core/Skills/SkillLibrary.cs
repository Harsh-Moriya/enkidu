using System.Text.RegularExpressions;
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
public static partial class SkillLibrary
{
    public const string FileName = "SKILL.md";

    private const int LongestName = 64;

    private const int LongestDescription = 1024;

    private const string Fence = "---";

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

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex NamePattern();

    // The skill, or what is wrong with the file.
    private static (Skill? Skill, string? Problem) Load(string name, string folder, string text)
    {
        if (Split(text) is not { } parts)
        {
            return (null, $"{FileName} must start with a {Fence} block holding name and description.");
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

        if (name.Length > LongestName || !NamePattern().IsMatch(name))
        {
            return (null, $"A skill's name has lowercase letters, digits and single hyphens only, and is at most {LongestName} characters.");
        }

        if (string.IsNullOrWhiteSpace(front.Description))
        {
            return (null, "The front matter has no description.");
        }

        var description = OneLine(front.Description);
        if (description.Length > LongestDescription)
        {
            return (null, $"The description is longer than {LongestDescription} characters.");
        }

        return parts.Body.Length == 0
            ? (null, $"{FileName} holds no instructions after the front matter.")
            : (new Skill(name, description, folder, parts.Body), null);
    }

    // The block between the first two fence lines, and the rest; null when the text does not start with one.
    private static (string Front, string Body)? Split(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        if (lines[0].TrimEnd() != Fence)
        {
            return null;
        }

        var end = Array.FindIndex(lines, 1, line => line.TrimEnd() == Fence);
        return end < 0
            ? null
            : (string.Join('\n', lines[1..end]), string.Join('\n', lines[(end + 1)..]).Trim());
    }

    private static string OneLine(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private sealed class SkillFront
    {
        public string? Name { get; set; }

        public string? Description { get; set; }
    }
}
