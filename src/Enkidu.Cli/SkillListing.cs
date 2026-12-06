using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>How the skills are shown.</summary>
internal static class SkillListing
{
    public static IEnumerable<string> Lines(SkillList skills)
    {
        foreach (var skill in skills.Items)
        {
            yield return $"{skill.Name}  {skill.Description}";
        }

        foreach (var problem in skills.Problems)
        {
            yield return $"(Left out: {problem.Folder}. {problem.Reason})";
        }

        if (skills.Items.Count == 0 && skills.Problems.Count == 0)
        {
            yield return "(There are no skills. A skill is a folder holding a SKILL.md, in the skills folder of the Enkidu home folder.)";
        }
    }
}
