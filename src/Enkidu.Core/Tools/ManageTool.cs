using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Team;

namespace Enkidu.Core.Tools;

/// <summary>
/// The tool <c>manage</c>: spaces and agents created and changed as the user asks in a chat. The model chooses the
/// values; <see cref="TeamEditor"/> writes the files. Every call is put to the user.
/// </summary>
public static class ManageTool
{
    public const string Name = "manage";

    /// <summary>Longer instructions are refused, as the user could not read all they are asked to allow.</summary>
    internal const int LongestInstructions = 8000;

    private static readonly ToolDefinition Definition = new(
        Name,
        "Creates, changes, renames and removes the user's spaces and agents. Use it only when the user asks for that, and "
        + "never write SPACE.md or AGENT.md yourself. Before creating one, ask the user about whatever they have not said "
        + "and you cannot tell: for a space what work belongs there, its working folder, instructions and a lead agent; "
        + "for an agent what it is for, how it should work, and whether it needs only some tools. Do not make up a folder "
        + "or a model. It checks that folders and names exist, so do not check them first. The user is shown the exact "
        + "change and asked to allow it. In a chat of a space it changes only that space and its agents. "
        + "\"edit\" changes only the fields given, except that instructions replaces all of them, so read the file first.",
        JsonElement.Parse(
            """
            {
              "type": "object",
              "properties": {
                "action": { "type": "string", "enum": ["create", "edit", "rename", "remove"] },
                "kind": { "type": "string", "enum": ["space", "agent"] },
                "name": { "type": "string", "description": "Lowercase letters, digits and hyphens. space:name for an agent of a space." },
                "new_name": { "type": "string", "description": "For rename." },
                "description": { "type": "string", "description": "What it is for, on one line. Required for create." },
                "instructions": { "type": "string" },
                "lead": { "type": "string", "description": "A space's lead agent." },
                "working_folder": { "type": "string", "description": "A space's folder, as a full path that exists." },
                "model": { "type": "string", "description": "An agent's model, as provider:model." },
                "reasoning": { "type": "string", "description": "An agent's reasoning level." },
                "tools": { "type": "array", "items": { "type": "string" }, "description": "An agent's tools. Leave out to give it all." },
                "delegates_to": { "type": "array", "items": { "type": "string" }, "description": "Agents an agent may hand work to." },
                "delegates_to_spaces": { "type": "array", "items": { "type": "string" }, "description": "Spaces an agent may hand work to." },
                "unset": { "type": "array", "items": { "type": "string" }, "description": "For edit: fields to take out of the file." }
              },
              "required": ["action", "kind", "name"]
            }
            """));

    public static Tool Create(TeamEditor editor) => new(
        Definition,
        (arguments, context) =>
        {
            var plan = Planned(arguments, context);
            return Refusing(() => new ToolIntent(plan(editor).Summary, MustAsk: true, AskEvenIfGranted: true));
        },
        (arguments, context, _) =>
        {
            var plan = Planned(arguments, context);
            return Task.FromResult<ToolOutput>(Refusing(() => editor.Make(plan)));
        });

    private static T Refusing<T>(Func<T> work)
    {
        try
        {
            return work();
        }
        catch (TeamException refused)
        {
            throw new ToolException(refused.Message);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ToolException($"The files could not be read: {exception.Message}");
        }
    }

    // What the arguments ask for, as it is to be asked of the editor.
    private static Func<TeamEditor, TeamPlan> Planned(JsonElement arguments, ToolContext context)
    {
        var action = ToolArguments.Text(arguments, "action", "create, edit, rename or remove");
        var kind = ToolArguments.Text(arguments, "kind", "space or agent") switch
        {
            "space" => TeamKind.Space,
            "agent" => TeamKind.Agent,
            _ => throw new ToolException("kind must be space or agent."),
        };
        var name = Within(context.Space, kind, action, ToolArguments.Text(arguments, "name", "which one").Trim());
        var change = new DefinitionChange(
            Description: Given(arguments, "description"),
            Instructions: Given(arguments, "instructions"),
            Lead: Given(arguments, "lead"),
            WorkingFolder: Given(arguments, "working_folder"),
            Model: Given(arguments, "model"),
            Reasoning: Given(arguments, "reasoning"),
            Tools: Listed(arguments, "tools"),
            DelegatesTo: Listed(arguments, "delegates_to"),
            DelegatesToSpaces: Listed(arguments, "delegates_to_spaces"),
            Unset: Listed(arguments, "unset") is { Count: > 0 } unset ? unset : null);
        if (change.Instructions?.Length > LongestInstructions)
        {
            throw new ToolException($"instructions can be at most {LongestInstructions} characters.");
        }

        return action switch
        {
            "create" => editor => editor.Create(kind, name, change),
            "edit" => editor => editor.Edit(kind, name, change),
            "rename" => Renaming(kind, name, ToolArguments.Text(arguments, "new_name", "what it is to be called").Trim()),
            "remove" => editor => editor.Remove(kind, name),
            _ => throw new ToolException("action must be create, edit, rename or remove."),
        };

        static Func<TeamEditor, TeamPlan> Renaming(TeamKind kind, string name, string newName) =>
            editor => editor.Edit(kind, name, new DefinitionChange(newName));
    }

    // A chat of a space changes only that space and its agents, and there a bare name means one of the space's.
    private static string Within(string? space, TeamKind kind, string action, string name)
    {
        if (space is null)
        {
            return name;
        }

        if (kind == TeamKind.Space)
        {
            return name == space && action != "create"
                ? name
                : throw new ToolException($"This chat is in the space {space}, so the only space it can change is that one.");
        }

        var own = name.Contains(':') ? name : $"{space}:{name}";
        return own.StartsWith($"{space}:", StringComparison.Ordinal)
            ? own
            : throw new ToolException($"This chat is in the space {space}, so the only agents it can change are the space's own.");
    }

    // Some models send an empty text for what they mean to leave out.
    private static string? Given(JsonElement arguments, string name) =>
        arguments.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString()!.Trim() is { Length: > 0 } text
            ? text
            : null;

    private static IReadOnlyList<string>? Listed(JsonElement arguments, string name)
    {
        if (!arguments.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String)
            ? [.. value.EnumerateArray().Select(item => item.GetString()!.Trim())]
            : throw new ToolException($"{name} must be a list of names.");
    }
}
