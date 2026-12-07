using System.Text.Json;
using Enkidu.Core.Models;
using Enkidu.Core.Skills;

namespace Enkidu.Core.Tools;

/// <summary>The tool <c>load_skill</c>: the instructions of one of the user's skills.</summary>
public static class LoadSkillTool
{
    public const string Name = "load_skill";

    private static readonly ToolDefinition Definition = new(
        Name,
        "Loads the instructions of one of the user's skills, which the system prompt lists. Call it before starting "
        + "a task that a skill is for, and follow what it returns.",
        JsonElement.Parse(
            """
            {
              "type": "object",
              "properties": {
                "name": { "type": "string", "description": "The skill's name, as listed." }
              },
              "required": ["name"]
            }
            """));

    public static Tool Create(EnkiduPaths paths) => new(
        Definition,
        (arguments, _) => new ToolIntent($"Load the skill {Requested(arguments)}"),
        (arguments, context, _) => Task.FromResult<ToolOutput>(Load(paths, context.Space, Requested(arguments))));

    private static string Requested(JsonElement arguments) => ToolArguments.Text(arguments, "name", "the skill to load").Trim();

    private static string Load(EnkiduPaths paths, string? space, string name)
    {
        var skills = SkillLibrary.Scan(paths, space).Skills;
        if (skills.FirstOrDefault(skill => skill.Name == name) is not { } found)
        {
            throw new ToolException(
                $"There is no skill named {name}. "
                + (skills.Count == 0 ? "There are no skills." : $"The skills are {string.Join(", ", skills.Select(skill => skill.Name))}."));
        }

        return $"The skill {found.Name}. Its folder is {found.Folder}, and a file it names is there; read it with read_file and its full path.\n\n{found.Body}";
    }
}
