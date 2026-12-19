using System.Text.Json;
using Enkidu.Core.Agents;
using Enkidu.Contracts;
using Enkidu.Core.Changes;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tools;

/// <summary>The tool <c>memory</c>: lines kept in <c>USER.md</c>, in the answering agent's <c>MEMORY.md</c> or in the space's.</summary>
public static class MemoryTool
{
    public const string Name = "memory";

    /// <summary>Most characters a memory file may hold, since the whole file goes into every prompt.</summary>
    internal const int LargestFile = 6000;

    private const string Bullet = "- ";

    private const int MostLinesListed = 5;

    private static readonly ToolDefinition Definition = new(
        Name,
        "Keeps what the user asks you to remember in later conversations, one short line at a time, and changes or drops a line "
        + "that is no longer true. Use it only when the user says outright to remember, save or forget something. A correction "
        + "or a fact they mention without asking you to keep it goes to suggest, not here. Use target \"user\" for facts about the user that any agent should know, and target \"agent\" "
        + "for how you in particular should work, and, in a conversation of a space, target \"space\" for facts about that "
        + "space and its work. Save only what will matter again, such as a preference, a correction "
        + "or a standing fact, never a secret or the contents of a file. "
        + "action \"add\" saves the line in text. \"replace\" puts text in place of the one line that holds match, and "
        + "\"remove\" drops it. Only lines that start with \"- \" can be replaced or removed.",
        JsonElement.Parse(
            """
            {
              "type": "object",
              "properties": {
                "target": { "type": "string", "enum": ["user", "agent", "space"], "description": "Whose memory: the user's, yours, or the space's." },
                "action": { "type": "string", "enum": ["add", "replace", "remove"] },
                "text": { "type": "string", "description": "The line to save, on one line. For add and replace." },
                "match": { "type": "string", "description": "Part of the one existing line to replace or remove. For replace and remove." }
              },
              "required": ["target", "action"]
            }
            """));

    public static Tool Create(EnkiduPaths paths, ChangeLog log) => new(
        Definition,
        (arguments, context) =>
        {
            // What is remembered goes into every later prompt, so the user is shown all of it.
            return new ToolIntent(Planned(arguments, context, paths, log).Summary);
        },
        (arguments, context, _) =>
        {
            // Planned again, in the log's lock, from the file as it is then: two chats may change the same file at once.
            var done = log.Make(() => Planned(arguments, context, paths, log).Change, new ChangeOrigin(context.ConversationId));
            return Task.FromResult<ToolOutput>(done);
        });

    /// <summary>What a call would do, as the user is shown it and as it is made, worked out from the file as it is now.</summary>
    /// <exception cref="ToolException">The call cannot be made.</exception>
    internal static HomePlan Planned(JsonElement arguments, ToolContext context, EnkiduPaths paths, ChangeLog log)
    {
        var change = Plan(arguments, context, paths, log);
        return new HomePlan($"{change.Verb} {change.Whose}:\n{Diff.Whole(change.Before, change.After)}", change.Recorded(paths));
    }

    private static Change Plan(JsonElement arguments, ToolContext context, EnkiduPaths paths, ChangeLog log)
    {
        var action = ToolArguments.Text(arguments, "action", "add, replace or remove");
        var (file, whose, space) = ToolArguments.Text(arguments, "target", "user, agent or space") switch
        {
            "user" => (paths.UserFile, "what is known about the user, in USER.md", null),
            "agent" => AgentFile(context, paths),
            "space" => SpaceFile(context, paths),
            _ => throw new ToolException("target must be user, agent or space."),
        };

        var raw = File.Exists(file) ? SharedFile.ReadAllText(file) : "";
        var lineEnding = raw.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var before = raw.ReplaceLineEndings("\n");
        var lines = before.Split('\n').ToList();
        if (lines is [.., ""])
        {
            lines.RemoveAt(lines.Count - 1);
        }

        string verb;
        string done;
        LineEdit edit;
        switch (action)
        {
            case "add":
                var added = Bullet + Line(arguments, "text", "the line to save");
                if (lines.Contains(added))
                {
                    throw new ToolException($"{added} is already saved.");
                }

                lines.Add(added);
                (verb, done, edit) = ("Add to", "Added to", new LineEdit("", null, added));
                break;
            case "replace":
                var replacement = Bullet + Line(arguments, "text", "the line to put in place of the old one");
                var replaced = Found(lines, arguments);
                (verb, done, edit) = ("Change", "Changed", new LineEdit("", lines[replaced], replacement));
                lines[replaced] = replacement;
                break;
            case "remove":
                var removed = Found(lines, arguments);
                (verb, done, edit) = ("Remove from", "Removed from", new LineEdit("", lines[removed], null));
                lines.RemoveAt(removed);
                break;
            default:
                throw new ToolException("action must be add, replace or remove.");
        }

        var after = lines.Count == 0 ? "" : string.Join('\n', lines) + "\n";
        if (after.Length > LargestFile && after.Length > before.Length)
        {
            throw new ToolException(
                $"That would make {whose} {after.Length} characters, and it may hold {LargestFile}. "
                + "Replace or remove older lines first, then add this one.");
        }

        return new Change(file, whose, verb, done, before, after, lineEnding, File.Exists(file) ? raw : null, log.SpaceIdOf(space), edit);
    }

    /// <summary>The agent's file; an agent that is not named is the lead agent.</summary>
    private static (string File, string Whose, string? Space) AgentFile(ToolContext context, EnkiduPaths paths)
    {
        var agent = context.Agent ?? AgentDefinition.OrchestratorName;
        var folder = context.AgentSpace is null ? $"agents/{agent}" : $"spaces/{context.AgentSpace}/agents/{agent}";
        return (paths.AgentMemoryFile(agent, context.AgentSpace), $"the memory of the agent {agent}, in {folder}/MEMORY.md", context.AgentSpace);
    }

    private static (string File, string Whose, string? Space) SpaceFile(ToolContext context, EnkiduPaths paths) =>
        context.Space is { } space
            ? (paths.SpaceMemoryFile(space), $"the memory of the space {space}, in spaces/{space}/MEMORY.md", space)
            : throw new ToolException("This conversation is in no space. Use target user or agent.");

    private static string Line(JsonElement arguments, string name, string purpose)
    {
        var text = ToolArguments.Text(arguments, name, purpose).Trim();
        if (text.StartsWith(Bullet, StringComparison.Ordinal))
        {
            text = text[Bullet.Length..].TrimStart();
        }

        return text.Length == 0 || text.Contains('\n') || text.Contains('\r') || text.Contains('\0')
            ? throw new ToolException($"{name} must be one line of text.")
            : text;
    }

    /// <summary>Where in the lines the one holding <c>match</c> is.</summary>
    private static int Found(List<string> lines, JsonElement arguments)
    {
        var match = ToolArguments.Text(arguments, "match", "part of the one line to change").Trim();
        if (match.Length == 0)
        {
            throw new ToolException("match must be part of one line.");
        }

        var found = Enumerable.Range(0, lines.Count)
            .Where(index => lines[index].StartsWith(Bullet, StringComparison.Ordinal)
                && lines[index].Contains(match, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (found.Count == 1)
        {
            return found[0];
        }

        var holding = found.Count == 0 ? "No line that starts with \"- \" holds" : $"{found.Count} lines hold";
        var shown = found.Count == 0
            ? lines.Where(line => line.StartsWith(Bullet, StringComparison.Ordinal)).Take(MostLinesListed).ToList()
            : found.Take(MostLinesListed).Select(index => lines[index]).ToList();
        var list = shown.Count == 0 ? "" : $" Lines include:\n{string.Join('\n', shown)}";
        throw new ToolException($"{holding} \"{match}\". Give part of exactly one line.{list}");
    }

    /// <param name="Before">The file with its line breaks as \n.</param>
    /// <param name="Raw">The file as it was written; null when it was not there.</param>
    /// <param name="Edit">The one line this takes out, puts in or swaps, with no path yet.</param>
    private sealed record Change(
        string File, string Whose, string Verb, string Done, string Before, string After, string LineEnding, string? Raw, Guid? SpaceId, LineEdit Edit)
    {
        /// <summary>The change to make, with the file as it will be written: its own line breaks, which are kept.</summary>
        public HomeChange Recorded(EnkiduPaths paths)
        {
            var path = Path.GetRelativePath(paths.Home, File).Replace('\\', '/');
            var written = After.Replace("\n", LineEnding);
            return new HomeChange(
                ChangeKinds.Memory, SpaceId, $"{Verb} {Whose}", $"{Done} {Whose}. It holds {After.Length} of the {LargestFile} characters it may.",
                new ChangeDetail([], [new FileEdit(path, Raw, written)], Lines: [Edit with { Path = path }]));
        }
    }
}
