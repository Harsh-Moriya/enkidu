using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Agents;
using Enkidu.Core.Changes;
using Enkidu.Core.Learning;
using Enkidu.Core.Models;
using Enkidu.Core.Spaces;
using Enkidu.Core.Team;

namespace Enkidu.Core.Tools;

/// <summary>
/// The tool <c>suggest</c>: puts a change to memory, knowledge, a skill, an agent or a space in the user's list, where it waits for
/// their answer. It changes nothing itself. Only what an agent could write with its own tools can be suggested, and only
/// text: never a model, tools, delegation, lead or working folder.
/// </summary>
public static class SuggestTool
{
    public const string Name = "suggest";

    private const int LongestShown = 2000;

    private static readonly ToolDefinition Definition = new(
        Name,
        "Puts a change you think is worth making in the user's list, where they read it, edit it and approve or reject it "
        + "later. Nothing changes until they approve, and you need not ask them in the chat. Use it for what you noticed "
        + "yourself: a correction they made that will matter again, a standing preference, a document worth keeping, a job "
        + "done the same way more than once that deserves a skill. When the user asks you outright to remember or change "
        + "something, use memory, knowledge or manage instead, which ask them at once. Give a subject of one line, and the "
        + "reason, which they read: what you saw and why it will matter again. Say what to write in text. kind memory: "
        + "action add, replace or remove a line (target user, agent or space; match names the line to replace or remove). "
        + "kind knowledge: action add (path in target, with description and text) or update. kind skill: action create "
        + "(name in target, with description and the steps in text) or edit. kind agent: action edit its description or "
        + "instructions (target is the agent's name; leave out for yourself). kind space: action edit the description or "
        + "instructions of this space. Never put a secret in a suggestion. In a review of earlier chats, chat is required: the id of "
        + "the chat where you saw it. What already waits or was turned down is not in your instructions: when there is some about "
        + "the same place, the first call adds nothing and lists it. None of it is approved, so never treat or state it as a fact. "
        + "If yours says no more than one of those, or was turned down, leave it; if it changes or contradicts a waiting one, "
        + "call again with replaces set to that one's id; if it is something else, call again with new set to true.",
        JsonElement.Parse(
            """
            {
              "type": "object",
              "properties": {
                "kind": { "type": "string", "enum": ["memory", "knowledge", "skill", "agent", "space"] },
                "action": { "type": "string", "enum": ["add", "replace", "remove", "update", "create", "edit"] },
                "subject": { "type": "string", "description": "What the suggestion is, on one line, for the list." },
                "reason": { "type": "string", "description": "Why you suggest it: what you saw, and why it will matter again." },
                "target": { "type": "string", "description": "Memory: user, agent or space. Knowledge: the document, such as career/cv. Skill: its name. Agent: its name; leave out for yourself." },
                "where": { "type": "string", "enum": ["global", "space"], "description": "For knowledge and skills: works everywhere, or only in the space of this chat." },
                "text": { "type": "string", "description": "A memory line on one line, the text of a document, or the steps of a skill or instructions." },
                "match": { "type": "string", "description": "Memory replace or remove: part of the one line." },
                "description": { "type": "string", "description": "A document's, skill's, agent's or space's description, on one line." },
                "new": { "type": "boolean", "description": "Only after suggest listed others about the same place: yours is still to be added beside them." },
                "replaces": { "type": "string", "description": "The id of a waiting suggestion that yours changes or contradicts, as suggest listed it. It is rewritten with yours." },
                "chat": { "type": "string", "description": "Only in a review of earlier chats: the id of the chat the suggestion comes from." }
              },
              "required": ["kind", "action", "subject", "reason"]
            }
            """));

    public static Tool Create(Suggestions suggestions, EnkiduPaths paths, ChatReader reader) => new(
        Definition,
        (arguments, _) => new ToolIntent($"Suggest: {ToolArguments.Text(arguments, "subject", "what it is, on one line").Trim()}"),
        (arguments, context, _) =>
        {
            var (change, spaceId) = Requested(arguments, context, paths);
            var subject = ToolArguments.Text(arguments, "subject", "what it is, on one line");
            var origin = new ChangeOrigin(SourceChat(arguments, context, reader));
            var replaces = Given(arguments, "replaces") is not { } named ? (Guid?)null
                : Guid.TryParse(named, out var id) ? id
                : throw new ToolException(Suggestions.NotReplaceable);
            try
            {
                var added = suggestions.Add(
                    change, subject, ToolArguments.Text(arguments, "reason", "why you suggest it"), spaceId, origin, context.Knowledge,
                    beside: SaidNew(arguments), replaces);
                context.Suggested?.Invoke(added.Id, added.Subject);
                var waiting = context.Review ? $" {suggestions.List(SuggestionStatuses.Waiting, null).Count} now wait in the list." : "";
                var done = replaces is null ? "Suggested" : "Rewrote the waiting suggestion";
                return Task.FromResult<ToolOutput>($"{done}: {added.Subject}. It is in the user's list and nothing has changed.{waiting} They decide later, so do not ask them about it now.");
            }
            catch (TeamException refused)
            {
                throw new ToolException(refused.Message);
            }
            catch (AlikeSuggestionsException others)
            {
                return Task.FromResult<ToolOutput>(Listed(others.Alike));
            }
        });

    private static string Listed(IReadOnlyList<AlikeSuggestion> alike) =>
        "Nothing was added yet. These wait or were turned down about the same place. None is approved, so they are not facts about the user:\n"
        + string.Concat(alike.Select(other =>
            (other.Status == SuggestionStatuses.Waiting ? $"- {other.Id}, waiting" : "- turned down")
            + $", \"{OneLine(other.Subject)}\": {OneLine(other.Text)}"
            + (other.Note is null ? "" : $" The user said: {OneLine(other.Note)}")
            + "\n"))
        + "If yours says no more than one of these, or was turned down, leave it. If it changes or contradicts a waiting one, call suggest "
        + "again with replaces set to its id. If it is something else, call again with new set to true.";

    // A document's text is many lines, and each of these is one.
    private static string OneLine(string? text)
    {
        var line = string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= LongestShown ? line : $"{line[..LongestShown]} (cut)";
    }

    private static bool SaidNew(JsonElement arguments) =>
        arguments.TryGetProperty("new", out var value)
        // Some models send a boolean as text.
        && (value.ValueKind == JsonValueKind.True || (value.ValueKind == JsonValueKind.String && value.GetString()!.Trim() == "true"));

    // The chat a suggestion comes from: the one being talked in, or in a review the earlier chat that was read, which must be one the review may read.
    private static Guid? SourceChat(JsonElement arguments, ToolContext context, ChatReader reader)
    {
        var given = Given(arguments, "chat");
        if (!context.Review)
        {
            return given is null ? context.ConversationId : throw new ToolException("chat is only for a review of earlier chats.");
        }

        return Guid.TryParse(given, out var chat) && reader.CanRead(chat, context.Space)
            ? chat
            : throw new ToolException("chat must be the id of a chat you may read, the one where you saw what you suggest.");
    }

    // What the arguments ask for, and the space it is for.
    private static (SuggestedChange Change, Guid? SpaceId) Requested(JsonElement arguments, ToolContext context, EnkiduPaths paths)
    {
        var kind = ToolArguments.Text(arguments, "kind", "memory, knowledge, skill, agent or space");
        var action = ToolArguments.Text(arguments, "action", "what to do");
        var target = Given(arguments, "target");
        var inSpace = context.Space is { } name ? SpaceLibrary.Scan(paths).Spaces.FirstOrDefault(space => space.Name == name) : null;
        var here = inSpace?.Id;
        var where = Given(arguments, "where") ?? "global";
        if (where is not ("global" or "space") || (where == "space" && inSpace is null))
        {
            throw new ToolException(where == "space" ? "This conversation is in no space, so where must be global." : "where must be global or space.");
        }

        var change = new SuggestedChange(kind, action, target, Text: Given(arguments, "text"), Match: Given(arguments, "match"), Description: Given(arguments, "description"));
        switch (kind)
        {
            case ChangeKinds.Memory:
                if (target is not ("user" or "agent" or "space"))
                {
                    throw new ToolException("For memory, target must be user, agent or space.");
                }

                return (change with { AgentId = target == "agent" ? Answering(context, paths)?.Id : null }, target == "space" ? here : null);
            case ChangeKinds.Knowledge or ChangeKinds.Skill:
                return (change, where == "space" ? here : null);
            case ChangeKinds.Agent:
                var agent = target is null ? Answering(context, paths) : Named(target, context, paths);
                // The lead agent is kept as no id, like a chat's agent.
                return (change with { Target = null, AgentId = agent?.Id }, null);
            case ChangeKinds.Space:
                var own = target ?? context.Space ?? throw new ToolException("Say which space in target.");
                return context.Space is { } mine && own != mine
                    ? throw new ToolException($"This chat is in the space {mine}, so the only space it can suggest changing is that one.")
                    : (change with { Target = own }, null);
            default:
                throw new ToolException("kind must be memory, knowledge, skill, agent or space.");
        }
    }

    // The agent that is answering; null for the lead agent, which has no id in a suggestion.
    private static AgentDefinition? Answering(ToolContext context, EnkiduPaths paths) =>
        context.Agent is null || (context.Agent == AgentDefinition.OrchestratorName && context.AgentSpace is null)
            ? null
            : AgentLibrary.ScanAll(paths).Agents.FirstOrDefault(agent => agent.Name == context.Agent && agent.Space == context.AgentSpace);

    // An agent by name; a bare name in a chat of a space means one of the space's.
    private static AgentDefinition? Named(string target, ToolContext context, EnkiduPaths paths)
    {
        var colon = target.IndexOf(':');
        var (space, name) = colon >= 0 ? (target[..colon], target[(colon + 1)..]) : (context.Space, target);
        if (context.Space is { } mine && space != mine)
        {
            throw new ToolException($"This chat is in the space {mine}, so the only agents it can suggest changing are the space's own.");
        }

        if (name == AgentDefinition.OrchestratorName && space is null)
        {
            return null;
        }

        return AgentLibrary.ScanAll(paths).Agents.FirstOrDefault(agent => agent.Name == name && agent.Space == space)
            ?? throw new ToolException($"There is no agent named {target}.");
    }

    // Some models send an empty text for what they mean to leave out.
    private static string? Given(JsonElement arguments, string name) =>
        arguments.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString()!.Trim() is { Length: > 0 } text
            ? text
            : null;
}
