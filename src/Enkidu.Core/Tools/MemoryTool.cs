using System.Text;
using System.Text.Json;
using Enkidu.Core.Agents;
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

    // Two chats may change the same file at once, and each reads it whole before writing it back.
    private static readonly Lock Writing = new();

    private static readonly ToolDefinition Definition = new(
        Name,
        "Keeps what is worth remembering in later conversations, one short line at a time, and changes or drops a line that "
        + "is no longer true. Use target \"user\" for facts about the user that any agent should know, and target \"agent\" "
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

    public static Tool Create(EnkiduPaths paths) => new(
        Definition,
        (arguments, context) =>
        {
            var change = Plan(arguments, context, paths);
            // What is remembered goes into every later prompt, so the user is shown all of it.
            return new ToolIntent($"{change.Verb} {change.Whose}:\n{Diff.Whole(change.Before, change.After)}");
        },
        (arguments, context, _) =>
        {
            lock (Writing)
            {
                var change = Plan(arguments, context, paths);
                Directory.CreateDirectory(Path.GetDirectoryName(change.File)!);
                File.WriteAllText(change.File, change.After.Replace("\n", change.LineEnding), new UTF8Encoding(false));
                return Task.FromResult<ToolOutput>(
                    $"{change.Done} {change.Whose}. It holds {change.After.Length} of the {LargestFile} characters it may.");
            }
        });

    /// <summary>What the call would make of the file, worked out from the file as it is now.</summary>
    private static Change Plan(JsonElement arguments, ToolContext context, EnkiduPaths paths)
    {
        var action = ToolArguments.Text(arguments, "action", "add, replace or remove");
        var (file, whose) = ToolArguments.Text(arguments, "target", "user, agent or space") switch
        {
            "user" => (paths.UserFile, "what is known about the user, in USER.md"),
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
        switch (action)
        {
            case "add":
                var added = Bullet + Line(arguments, "text", "the line to save");
                if (lines.Contains(added))
                {
                    throw new ToolException($"{added} is already saved.");
                }

                lines.Add(added);
                (verb, done) = ("Add to", "Added to");
                break;
            case "replace":
                var replacement = Bullet + Line(arguments, "text", "the line to put in place of the old one");
                lines[Found(lines, arguments)] = replacement;
                (verb, done) = ("Change", "Changed");
                break;
            case "remove":
                lines.RemoveAt(Found(lines, arguments));
                (verb, done) = ("Remove from", "Removed from");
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

        return new Change(file, whose, verb, done, before, after, lineEnding);
    }

    /// <summary>The agent's file; an agent that is not named is the lead agent.</summary>
    private static (string File, string Whose) AgentFile(ToolContext context, EnkiduPaths paths)
    {
        var agent = context.Agent ?? AgentDefinition.OrchestratorName;
        var folder = context.AgentSpace is null ? $"agents/{agent}" : $"spaces/{context.AgentSpace}/agents/{agent}";
        return (paths.AgentMemoryFile(agent, context.AgentSpace), $"the memory of the agent {agent}, in {folder}/MEMORY.md");
    }

    private static (string File, string Whose) SpaceFile(ToolContext context, EnkiduPaths paths) =>
        context.Space is { } space
            ? (paths.SpaceMemoryFile(space), $"the memory of the space {space}, in spaces/{space}/MEMORY.md")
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

    private sealed record Change(string File, string Whose, string Verb, string Done, string Before, string After, string LineEnding);
}
