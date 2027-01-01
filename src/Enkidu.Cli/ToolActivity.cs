using System.Text.Json;
using Enkidu.Cli.Live;

namespace Enkidu.Cli;

/// <summary>
/// What a tool call is for, in words a person would use, so that the chat can say "Reading notes.txt" and not show
/// the call itself.
/// </summary>
/// <param name="Kind">What calls of the same sort are counted under.</param>
/// <param name="Active">What is going on while the call runs.</param>
/// <param name="Done">What was done, once it has run.</param>
/// <param name="Many">What was done by several calls of this kind; <c>{0}</c> is how many.</param>
internal sealed record ToolActivity(string Kind, string Active, string Done, string Many)
{
    private const int LongestShown = 40;

    /// <summary>The words for a call, from its tool and the arguments the model wrote, which may not be valid.</summary>
    public static ToolActivity Of(string tool, string arguments)
    {
        var args = Parse(arguments);
        return tool switch
        {
            "read_file" => Make("read", "Reading", "Read", "Read {0} files", File(args)),
            "write_file" => Make("write", "Writing", "Wrote", "Wrote {0} files", File(args)),
            "edit_file" => Make("edit", "Editing", "Edited", "Edited {0} files", File(args)),
            "shell" => new("shell", "Running a command", "Ran a command", "Ran {0} commands"),
            "web_search" => Make("search", "Searching the web", "Searched the web", "Searched the web {0} times", Text(args, "query") is { Length: > 0 } query ? $"for “{query}”" : ""),
            "web_fetch" => Make("fetch", "Reading", "Read", "Read {0} web pages", Host(args)),
            "send_file" => Make("send", "Sending", "Sent", "Sent {0} files", File(args)),
            "create_image" => new("image", "Creating an image", "Created an image", "Created {0} images"),
            "memory" => new("memory", "Updating memory", "Updated memory", "Updated memory {0} times"),
            "read_knowledge" => new("knowledge", "Reading the knowledge notes", "Read the knowledge notes", "Read the knowledge notes {0} times"),
            "knowledge" => new("knowledge-edit", "Updating the knowledge notes", "Updated the knowledge notes", "Updated the knowledge notes {0} times"),
            "about_enkidu" => Make("about", "Reading its guide", "Read its guide", "Read its guide {0} times", Text(args, "topic") is { Length: > 0 } topic ? $"on {topic}" : ""),
            "check_enkidu" => new("check", "Checking how it is doing", "Checked how it is doing", "Checked how it is doing {0} times"),
            "load_skill" => Make("skill", "Loading the skill", "Loaded the skill", "Loaded {0} skills", Text(args, "name")),
            "delegate" => Make("delegate", "Handing the work over", "Handed work over", "Handed work over {0} times", Text(args, "agent") is { Length: > 0 } agent ? $"to {agent}" : ""),
            "spawn" => new("spawn", "Starting a sub-agent", "Used a sub-agent", "Used {0} sub-agents"),
            "manage" => new("manage", "Changing your setup", "Changed your setup", "Changed your setup {0} times"),
            "read_chats" => new("chats", "Reading earlier chats", "Read earlier chats", "Read earlier chats {0} times"),
            "ask_user" => new("ask", "Asking you", "Asked you", "Asked you {0} questions"),
            "use_server" => Make("server", "Connecting to", "Connected to", "Connected to {0} servers", Text(args, "name") is { Length: > 0 } server ? server : "a server"),
            _ => Make("tool:" + tool, "Using", "Used", "Used " + Name(tool) + " {0} times", Name(tool)),
        };
    }

    /// <summary>One line for what the calls of a batch did, such as "Read 3 files · Ran a command".</summary>
    public static string Summary(IEnumerable<ToolActivity> done) =>
        string.Join(" · ", done.GroupBy(activity => activity.Kind).Select(group =>
            group.Count() == 1 ? group.First().Done : string.Format(System.Globalization.CultureInfo.InvariantCulture, group.First().Many, group.Count())));

    private static ToolActivity Make(string kind, string active, string done, string many, string subject) =>
        subject.Length == 0
            ? new(kind, active, done, many)
            : new(kind, $"{active} {subject}", $"{done} {subject}", many);

    private static JsonElement? Parse(string arguments)
    {
        try
        {
            using var document = JsonDocument.Parse(arguments);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Text(JsonElement? args, string name) =>
        args is { } root && root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? Cells.Truncate(value.GetString()!.ReplaceLineEndings(" ").Trim(), LongestShown)
            : "";

    // A file is named by its last part, since the whole path is long and the folder is the chat's own.
    private static string File(JsonElement? args)
    {
        var path = Text(args, "path");
        return path.Length == 0 ? "a file" : path[(path.LastIndexOfAny(['/', '\\']) + 1)..] is { Length: > 0 } last ? last : path;
    }

    private static string Host(JsonElement? args) =>
        Uri.TryCreate(Text(args, "url"), UriKind.Absolute, out var address) ? address.Host : "a web page";

    private static string Name(string tool) => tool.Replace('_', ' ');
}
