using System.Text.Json;
using Enkidu.Core.Changes;
using Enkidu.Core.Knowledge;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tools;

/// <summary>
/// The tool <c>knowledge</c>: documents added, changed, moved and retired as the user asks in a chat. The model chooses the
/// values; <see cref="KnowledgeEditor"/> writes the files. The user is shown the change before it is made.
/// </summary>
public static class KnowledgeTool
{
    public const string Name = "knowledge";

    private static readonly ToolDefinition Definition = new(
        Name,
        "Keeps what the user wants to be able to look up later as documents in their knowledge, which read_knowledge reads. "
        + "Use it for something that is too long for the memory tool or that is about one topic, such as a career history "
        + "or what a project is for, and not for a line about how to work with the user. Look first: read_knowledge shows "
        + "what exists and which layer a document is kept in, so that you change a document rather than add a second one "
        + "on the same topic. A document has a path such as career/cv (folders by topic, at most 3 deep), a description of "
        + "one line that says what it holds and when it matters, and text of at most 4000 characters. Never save a secret. "
        + "action \"add\" makes a new document from description and text. \"update\" gives description, text or both: "
        + "text replaces all of the old text, so read the document first and keep what is still true. \"move\" gives the "
        + "document the path in to. \"retire\" takes it out of the knowledge and keeps it aside. where is global for knowledge "
        + "that works everywhere, and space for the knowledge of the space this conversation is in. The user is shown the "
        + "change and asked to allow it.",
        JsonElement.Parse(
            """
            {
              "type": "object",
              "properties": {
                "action": { "type": "string", "enum": ["add", "update", "move", "retire"] },
                "where": { "type": "string", "enum": ["global", "space"], "description": "Which knowledge: the one that works everywhere, or this space's." },
                "path": { "type": "string", "description": "The document, such as career/cv. Lowercase letters, digits and hyphens." },
                "description": { "type": "string", "description": "What the document holds and when it matters, on one line. Required for add." },
                "text": { "type": "string", "description": "The text of the document. Required for add; for update it replaces the old text." },
                "to": { "type": "string", "description": "For move: the new path." }
              },
              "required": ["action", "where", "path"]
            }
            """));

    public static Tool Create(KnowledgeEditor editor) => new(
        Definition,
        (arguments, context) =>
        {
            var plan = Planned(arguments, context);
            return Refusing(() => new ToolIntent(plan(editor).Summary));
        },
        (arguments, context, _) =>
        {
            var plan = Planned(arguments, context);
            return Task.FromResult<ToolOutput>(Refusing(() => editor.Make(plan, new ChangeOrigin(context.ConversationId))));
        });

    private static T Refusing<T>(Func<T> work)
    {
        try
        {
            return work();
        }
        catch (KnowledgeException refused)
        {
            throw new ToolException(refused.Message);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ToolException($"The files could not be read: {exception.Message}");
        }
    }

    // What the arguments ask for, as it is to be asked of the editor.
    private static Func<KnowledgeEditor, HomePlan> Planned(JsonElement arguments, ToolContext context)
    {
        var action = ToolArguments.Text(arguments, "action", "add, update, move or retire");
        var space = ToolArguments.Text(arguments, "where", "global or space") switch
        {
            "global" => null,
            "space" => context.Space ?? throw new ToolException("This conversation is in no space. Use where global."),
            _ => throw new ToolException("where must be global or space."),
        };
        var path = ToolArguments.Text(arguments, "path", "which document");
        var allowed = context.Knowledge;
        return action switch
        {
            "add" => editor => editor.Add(
                space, path, Given(arguments, "description") ?? throw Missing("description", action), Given(arguments, "text") ?? throw Missing("text", action), allowed),
            "update" => editor => editor.Update(space, path, Given(arguments, "description"), Given(arguments, "text"), allowed),
            "move" => editor => editor.Move(space, path, Given(arguments, "to") ?? throw Missing("to", action), allowed),
            "retire" => editor => editor.Retire(space, path, allowed),
            _ => throw new ToolException("action must be add, update, move or retire."),
        };
    }

    private static string? Given(JsonElement arguments, string name) =>
        arguments.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString()!.Trim() is { Length: > 0 } text
            ? text
            : null;

    private static ToolException Missing(string name, string action) => new($"{name} is required for {action}.");
}
