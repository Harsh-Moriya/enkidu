using System.Text.Json;
using System.Text.Json.Nodes;
using Enkidu.Contracts;
using Enkidu.Core.Changes;
using Enkidu.Core.Models;
using Enkidu.Core.Tasks;
using Enkidu.Core.Team;

namespace Enkidu.Core.Tools;

/// <summary>
/// The tool <c>manage</c>: spaces, agents, skills and tasks created and changed as the user asks in a chat. The model chooses the
/// values; <see cref="TeamEditor"/> and <see cref="TaskEditor"/> write the files. Every call is put to the user.
/// </summary>
public static class ManageTool
{
    public const string Name = "manage";

    /// <summary>Longer instructions are refused, as the user could not read all they are asked to allow.</summary>
    internal const int LongestInstructions = 8000;

    private static readonly ToolDefinition Definition = new(
        Name,
        "Creates, changes, renames and removes the user's spaces, agents, skills and tasks. Use it only when the user asks for that, "
        + "and never write SPACE.md, AGENT.md, SKILL.md or a task file yourself. Before creating one, ask the user about whatever they "
        + "have not said and you cannot tell: for a space what work belongs there, its working folder, instructions and a "
        + "lead agent; for an agent what it is for, how it should work, and whether it needs only some tools; for a task what "
        + "it is to do, and when; for a skill what job it is for and the steps to follow (description says when to use it, "
        + "instructions are the steps, and only those two are written). Do not make up a folder or a model. It checks that folders and names exist, so do not "
        + "check them first. The user is shown the exact change and asked to allow it. In a chat of a space it changes only "
        + "that space, its agents and its tasks. \"edit\" changes only the fields given, except that instructions (of a "
        + "space or agent) and prompt (of a task) replace all of them, so read the file first. A task is held until it is "
        + "released, and then runs: at once if it has no time, at its time if it has one (at, once; or cron, over and "
        + "over). Make a task released only when the user asked for it to run, such as \"every morning at 8, do ...\"; "
        + "when they only asked to add or note a task, leave released out. A released task is not changed that way later.",
        JsonElement.Parse(
            """
            {
              "type": "object",
              "properties": {
                "action": { "type": "string", "enum": ["create", "edit", "rename", "remove"] },
                "kind": { "type": "string", "enum": ["space", "agent", "skill", "task"] },
                "name": { "type": "string", "description": "Lowercase letters, digits and hyphens. space:name for an agent, skill or task of a space." },
                "new_name": { "type": "string", "description": "For rename." },
                "description": { "type": "string", "description": "What it is for, on one line. Required for create." },
                "instructions": { "type": "string", "description": "A space's or agent's instructions, or the steps of a skill." },
                "lead": { "type": "string", "description": "A space's lead agent." },
                "working_folder": { "type": "string", "description": "A space's folder, as a full path that exists." },
                "model": { "type": "string", "description": "An agent's model, as provider:model." },
                "reasoning": { "type": "string", "description": "An agent's reasoning level." },
                "tools": { "type": "array", "items": { "type": "string" }, "description": "An agent's tools. Leave out to give it all." },
                "delegates_to": { "type": "array", "items": { "type": "string" }, "description": "Agents an agent may hand work to." },
                "delegates_to_spaces": { "type": "array", "items": { "type": "string" }, "description": "Spaces an agent may hand work to." },
                "title": { "type": "string", "description": "A task: what it is, on one line. Required for create." },
                "prompt": { "type": "string", "description": "A task: what the agent is asked to do. Required for create." },
                "agent": { "type": "string", "description": "A task: the agent that does it. Leave out to let the lead agent choose." },
                "cron": { "type": "string", "description": "A task: five fields, such as \"0 8 * * 1-5\", to run over and over." },
                "at": { "type": "string", "description": "A task: yyyy-MM-ddTHH:mm in its time zone, to run once at that time." },
                "timezone": { "type": "string", "description": "A task: the time zone of cron or at, such as Europe/London. Leave out for the one Enkidu keeps, which the line at the start of a message names." },
                "catch_up": { "type": "string", "enum": ["once", "skip"], "description": "A recurring task: whether to run once for times missed while off, or skip them." },
                "cap_usd": { "type": "number", "description": "A task: the most a run may spend, in dollars, before it is stopped. Leave out for no limit of its own." },
                "hold_hours": { "type": "number", "description": "A task: the hours a run waits for the user to answer a question about a call, before it is declined. Leave out for 12." },
                "released": { "type": "boolean", "description": "For create of a task: true only if the user asked for it to run. Otherwise leave out and it is held." },
                "unset": { "type": "array", "items": { "type": "string" }, "description": "For edit: fields to take out of the file." }
              },
              "required": ["action", "kind", "name"]
            }
            """));

    /// <summary>A change as asked for: what it would do, to show the user, doing it, and whether a yes takes the passkey.</summary>
    private sealed record Change(Func<string> Summary, Func<string> Make, Func<bool>? NeedsPasskey = null);

    public static Tool Create(TeamEditor editor, TaskEditor tasks, IReadOnlyCollection<ITaskRunner> runners) => new(
        Offering(runners),
        (arguments, context) =>
        {
            var change = Planned(arguments, context, editor, tasks, allowed: false);
            return Refusing(() => new ToolIntent(
                change.Summary(), MustAsk: true, AskEvenIfGranted: true, NeedsPasskey: change.NeedsPasskey?.Invoke() ?? false));
        },
        (arguments, context, _) =>
        {
            var change = Planned(arguments, context, editor, tasks, allowed: true);
            return Task.FromResult<ToolOutput>(Refusing(change.Make));
        });

    // A model is told of a runner only where there is one to choose.
    private static ToolDefinition Offering(IReadOnlyCollection<ITaskRunner> runners)
    {
        if (runners.Count == 0)
        {
            return Definition;
        }

        var schema = JsonNode.Parse(Definition.Parameters.GetRawText())!;
        var properties = schema["properties"]!.AsObject();
        properties["runner"] = new JsonObject
        {
            ["type"] = "string",
            ["enum"] = new JsonArray([.. runners.Select(runner => (JsonNode)runner.Name)]),
            ["description"] = "A task: who does it, in folder, in place of Enkidu's own agents. Leave out for them.",
        };
        properties["folder"] = new JsonObject
        {
            ["type"] = "string",
            ["description"] = "A task with a runner: the folder it works in, as a full path.",
        };
        return Definition with
        {
            Description = Definition.Description + string.Concat(runners.Select(runner => $" {runner.Description}")),
            Parameters = JsonSerializer.SerializeToElement(schema),
        };
    }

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

    // What the arguments ask for, as it is to be asked of the editor. A call is run only once the user allowed it.
    private static Change Planned(JsonElement arguments, ToolContext context, TeamEditor editor, TaskEditor tasks, bool allowed)
    {
        var action = ToolArguments.Text(arguments, "action", "create, edit, rename or remove");
        var kindName = ToolArguments.Text(arguments, "kind", "space, agent, skill or task");
        if (kindName is not ("space" or "agent" or "skill" or "task"))
        {
            throw new ToolException("kind must be space, agent, skill or task.");
        }

        var name = Within(context.Space, kindName, action, ToolArguments.Text(arguments, "name", "which one").Trim());
        if (kindName == "task")
        {
            var plan = PlannedTask(arguments, action, name, allowed);
            var named = new TaskChange(Runner: Given(arguments, "runner"), Folder: Given(arguments, "folder"));
            return new Change(
                () => plan(tasks).Summary, () => tasks.Make(plan), () => action != "remove" && tasks.ForRunner(name, named));
        }

        var kind = kindName switch { "space" => TeamKind.Space, "skill" => TeamKind.Skill, _ => TeamKind.Agent };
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

        Func<TeamEditor, HomePlan> team = action switch
        {
            "create" => editor => editor.Create(kind, name, change),
            "edit" => editor => editor.Edit(kind, name, change),
            "rename" => Renaming(kind, name, ToolArguments.Text(arguments, "new_name", "what it is to be called").Trim()),
            "remove" => editor => editor.Remove(kind, name),
            _ => throw new ToolException("action must be create, edit, rename or remove."),
        };
        var origin = new ChangeOrigin(context.ConversationId);
        return new Change(() => team(editor).Summary, () => editor.Make(team, origin));

        static Func<TeamEditor, HomePlan> Renaming(TeamKind kind, string name, string newName) =>
            editor => editor.Edit(kind, name, new DefinitionChange(newName));
    }

    private static Func<TaskEditor, TeamPlan> PlannedTask(JsonElement arguments, string action, string name, bool allowed)
    {
        var change = new TaskChange(
            Title: Given(arguments, "title"),
            Prompt: Given(arguments, "prompt"),
            Agent: Given(arguments, "agent"),
            Cron: Given(arguments, "cron"),
            At: Given(arguments, "at"),
            TimeZone: Given(arguments, "timezone"),
            CatchUp: Given(arguments, "catch_up"),
            HoldHours: Number(arguments, "hold_hours"),
            CapUsd: Number(arguments, "cap_usd"),
            Runner: Given(arguments, "runner"),
            Folder: Given(arguments, "folder"),
            Unset: Listed(arguments, "unset") is { Count: > 0 } unset ? unset : null,
            Released: arguments.TryGetProperty("released", out var released) ? released.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Null => null,
                _ => throw new ToolException("released must be true or false."),
            } : null);
        if (change.Prompt?.Length > LongestInstructions)
        {
            throw new ToolException($"prompt can be at most {LongestInstructions} characters.");
        }

        return action switch
        {
            "create" => editor => editor.Create(name, change, allowed),
            "edit" => editor => editor.Edit(name, change, allowed),
            "rename" => editor => editor.Edit(name, new TaskChange(ToolArguments.Text(arguments, "new_name", "what it is to be called").Trim())),
            "remove" => editor => editor.Remove(name),
            _ => throw new ToolException("action must be create, edit, rename or remove."),
        };
    }

    // A chat of a space changes only that space and its agents, and there a bare name means one of the space's.
    private static string Within(string? space, string kind, string action, string name)
    {
        if (space is null)
        {
            return name;
        }

        if (kind == "space")
        {
            return name == space && action != "create"
                ? name
                : throw new ToolException($"This chat is in the space {space}, so the only space it can change is that one.");
        }

        var own = name.Contains(':') ? name : $"{space}:{name}";
        return own.StartsWith($"{space}:", StringComparison.Ordinal)
            ? own
            : throw new ToolException($"This chat is in the space {space}, so the only {kind}s it can change are the space's own.");
    }

    // Some models send an empty text for what they mean to leave out.
    private static string? Given(JsonElement arguments, string name) =>
        arguments.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString()!.Trim() is { Length: > 0 } text
            ? text
            : null;

    private static double? Number(JsonElement arguments, string name)
    {
        if (!arguments.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.Number ? value.GetDouble() : throw new ToolException($"{name} must be a number.");
    }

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
