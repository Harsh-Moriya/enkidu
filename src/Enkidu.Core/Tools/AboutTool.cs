using System.Text;
using System.Text.Json;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tools;

/// <summary>The tool <c>about_enkidu</c>: the guide to Enkidu, which is the project's README, read one topic at a time.</summary>
public static class AboutTool
{
    public const string Name = "about_enkidu";

    private const string Between = " > ";

    // A model told only that there is more under a topic may answer without it, so it is given whole when it is not long.
    private const int LongestWhole = 18_000;

    private static readonly ToolDefinition Definition = new(
        Name,
        "Reads the guide to Enkidu, the program you are: what it can do, its commands and settings, tasks, approvals, "
        + "the web app, Telegram and the rest. Give a topic, or none for the list of them.",
        JsonElement.Parse(
            """
            {
              "type": "object",
              "properties": {
                "topic": { "type": "string", "description": "A topic's name, as listed. A part of a topic is named after it, as in \"Tools > Approvals\"." }
              }
            }
            """));

    private static readonly IReadOnlyList<Topic> Topics = Read(Guide());

    /// <summary>The names of the topics that are not part of another.</summary>
    internal static IEnumerable<string> MainTopics => Topics.Select(topic => topic.Name).Where(name => !name.Contains(Between, StringComparison.Ordinal));

    public static Tool Create() => new(
        Definition,
        (arguments, _) => new ToolIntent(Asked(arguments) is { } asked ? $"Read Enkidu's guide: {asked}" : "List the topics of Enkidu's guide"),
        (arguments, _, _) => Task.FromResult<ToolOutput>(Asked(arguments) is { } asked ? Say(asked) : List()));

    /// <summary>
    /// The topics of a Markdown text, each a heading with the text up to the next one. A topic under another is named after
    /// it. The title is a topic too, and names nothing under it.
    /// </summary>
    internal static IReadOnlyList<Topic> Read(string markdown)
    {
        var topics = new List<Topic>();
        var path = new List<(int Level, string Title)>();
        var text = new StringBuilder();
        string? name = null;
        var fenced = false;
        foreach (var line in markdown.ReplaceLineEndings("\n").Split('\n'))
        {
            fenced ^= line.TrimStart().StartsWith("```", StringComparison.Ordinal);
            // A # inside a block of code is a comment of the code, not a heading.
            var level = fenced ? 0 : line.TakeWhile(character => character == '#').Count();
            if (level == 0 || line.Length == level || line[level] != ' ')
            {
                text.Append(line).Append('\n');
                continue;
            }

            Close();
            var title = line[(level + 1)..].Trim();
            path.RemoveAll(part => part.Level >= level);
            if (level > 1)
            {
                path.Add((level, title));
            }

            name = level > 1 ? string.Join(Between, path.Select(part => part.Title)) : title;
        }

        Close();
        return topics;

        void Close()
        {
            if (name is not null)
            {
                topics.Add(new Topic(name, text.ToString().Trim()));
            }

            text.Clear();
        }
    }

    private static string? Asked(JsonElement arguments) =>
        arguments.TryGetProperty("topic", out var value) && value.ValueKind == JsonValueKind.String && value.GetString()!.Trim() is { Length: > 0 } asked
            ? asked
            : null;

    // By the whole name, else by its last part, where the topic nearest the top is meant.
    private static string Say(string asked)
    {
        var found = Topics.FirstOrDefault(topic => topic.Name.Equals(asked, StringComparison.OrdinalIgnoreCase))
            ?? Topics.Where(topic => topic.Name.Split(Between)[^1].Equals(asked, StringComparison.OrdinalIgnoreCase))
                .MinBy(topic => topic.Name.Split(Between).Length)
            ?? throw new ToolException($"There is no topic {asked}. {List()}");
        var under = Topics.Where(topic => topic.Name.StartsWith(found.Name + Between, StringComparison.Ordinal)).ToList();
        var whole = string.Join("\n\n", under.Prepend(found).Select(Written));
        if (whole.Length <= LongestWhole)
        {
            return whole;
        }

        var parts = under.Select(topic => topic.Name).Where(name => !name[(found.Name.Length + Between.Length)..].Contains(Between, StringComparison.Ordinal));
        return $"{Written(found)}\n\nUnder it: {string.Join(", ", parts)}";
    }

    private static string Written(Topic topic) => $"# {topic.Name}\n\n{topic.Text}";

    private static string List() => $"The topics of the guide are: {string.Join(", ", MainTopics)}.";

    private static string Guide()
    {
        using var stream = typeof(AboutTool).Assembly.GetManifestResourceStream("Guide.md")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    internal sealed record Topic(string Name, string Text);
}
