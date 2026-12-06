using System.Globalization;
using System.Text;
using Enkidu.Contracts;

namespace Enkidu.Core.Conversations;

/// <summary>A conversation written out as a Markdown document.</summary>
public static class ConversationExport
{
    public static string ToMarkdown(ConversationDetail conversation)
    {
        var summary = conversation.Summary;
        var document = new StringBuilder();
        document.Append("# ").Append(OneLine(summary.Title ?? summary.Preview ?? "Untitled chat")).Append("\n\n");
        document.Append("- Started: ").Append(Utc(summary.CreatedAt)).Append('\n');
        document.Append("- Last active: ").Append(Utc(summary.UpdatedAt)).Append('\n');
        if (summary.WorkingDirectory is not null)
        {
            document.Append("- Working folder: ").Append(OneLine(summary.WorkingDirectory)).Append('\n');
        }

        if (summary.Model is not null)
        {
            document.Append("- Model: ").Append(OneLine(summary.Model)).Append('\n');
        }

        foreach (var message in conversation.Messages)
        {
            switch (message.Role)
            {
                case MessageRoles.User:
                    Section(document, "You", WithImageMarkers(message));
                    break;

                case MessageRoles.Assistant:
                    if (message.Content.Length > 0 || message.ToolCalls is null)
                    {
                        Section(document, "Enkidu", message.Content);
                    }

                    foreach (var call in message.ToolCalls ?? [])
                    {
                        document.Append("\n### Tool call: ").Append(OneLine(call.Name)).Append("\n\n");
                        Fenced(document, call.Arguments);
                    }

                    break;

                default:
                    document.Append("\n### Tool result: ").Append(OneLine(message.Tool ?? "tool")).Append(message.Failed ? " (failed)" : "").Append("\n\n");
                    Fenced(document, WithImageMarkers(message, "\n"));
                    break;
            }
        }

        return document.ToString();
    }

    // The images themselves are not in the document, so each is named where it was sent.
    private static string WithImageMarkers(StoredMessage message, string separator = "\n\n") => message.Images is null
        ? message.Content
        : string.Join(separator, message.Images.Select(image => $"[image: {image.MediaType}]").Prepend(message.Content).Where(part => part.Length > 0));

    private static void Section(StringBuilder document, string speaker, string text) =>
        document.Append("\n## ").Append(speaker).Append("\n\n").Append(text.TrimEnd()).Append('\n');

    // A fence longer than any run of backticks inside, so that what is quoted cannot end it.
    private static void Fenced(StringBuilder document, string text)
    {
        var longest = 0;
        var run = 0;
        foreach (var c in text)
        {
            run = c == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        var fence = new string('`', Math.Max(3, longest + 1));
        document.Append(fence).Append('\n').Append(text.TrimEnd('\n')).Append('\n').Append(fence).Append('\n');
    }

    private static string OneLine(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Utc(DateTimeOffset time) =>
        time.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
}
