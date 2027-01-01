using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Accounts;

/// <summary>The tools for the account's mail.</summary>
internal static class OutlookMail
{
    private const string Listed = "id,from,toRecipients,subject,receivedDateTime,isRead,bodyPreview,hasAttachments";

    private const string Id = """{"type":"object","properties":{"id":{"type":"string","description":"The message's id."}},"required":["id"]}""";

    private const string Written = """
        {"type":"object","properties":{
          "to":{"type":"array","items":{"type":"string"},"description":"Email addresses."},
          "cc":{"type":"array","items":{"type":"string"}},
          "bcc":{"type":"array","items":{"type":"string"}},
          "subject":{"type":"string"},
          "body":{"type":"string","description":"Plain text."}},
         "required":["to","subject","body"]}
        """;

    public static IReadOnlyList<GraphTool> Tools { get; } =
    [
        new("search_messages", "Lists messages, newest first. With a query it searches all mail for it.",
            """
            {"type":"object","properties":{
              "query":{"type":"string","description":"Words to look for, or a property such as from:ana or subject:invoice."},
              "folder":{"type":"string","enum":["inbox","sentitems","drafts","archive","junkemail","deleteditems"],"description":"The folder to list when there is no query; the inbox if left out."},
              "unread":{"type":"boolean","description":"Only unread messages, when there is no query."},
              "limit":{"type":"integer","description":"How many, at most 50; 15 if left out."}}}
            """,
            SearchAsync),
        new("get_message", "Reads one message.", Id, GetAsync),
        new("create_draft", "Puts a message in Drafts without sending it.", Written,
            async (graph, given, cancellationToken) =>
            {
                var draft = await graph.PostAsync("/me/messages", Message(given), cancellationToken);
                return $"Saved as a draft, id {Graph.Text(draft, "id")}.";
            }),
        new("send_message", "Sends a new message. The user is asked first.", Written,
            async (graph, given, cancellationToken) =>
            {
                await graph.PostAsync("/me/sendMail", new JsonObject { ["message"] = Message(given) }, cancellationToken);
                return "Sent.";
            },
            (_, given, _) => Task.FromResult<string?>(
                $"Send message with Outlook\n\n{Addressed(given.List("to"), given.List("cc"), given.List("bcc"), given.Required("subject"))}\n\n{given.Required("body")}")),
        new("reply", "Replies to a message. The user is asked first.",
            """
            {"type":"object","properties":{
              "id":{"type":"string","description":"The message replied to."},
              "body":{"type":"string","description":"Plain text."},
              "all":{"type":"boolean","description":"To everyone it went to, not only its sender."}},
             "required":["id","body"]}
            """,
            ReplyAsync,
            async (graph, given, cancellationToken) =>
            {
                var (message, to, cc) = await AnsweringAsync(graph, given, cancellationToken);
                return $"Reply with Outlook\n\n{Addressed(to, cc, [], "Re: " + Graph.Text(message, "subject"))}\n\n{given.Required("body")}";
            }),
        new("forward", "Forwards a message, with its attachments. The user is asked first.",
            """
            {"type":"object","properties":{
              "id":{"type":"string","description":"The message forwarded."},
              "to":{"type":"array","items":{"type":"string"},"description":"Email addresses."},
              "body":{"type":"string","description":"Plain text to put above it."}},
             "required":["id","to"]}
            """,
            async (graph, given, cancellationToken) =>
            {
                await graph.PostAsync(
                    $"/me/messages/{given.Id()}/forward",
                    new JsonObject { ["comment"] = given.Text("body") ?? "", ["toRecipients"] = Graph.Recipients(Someone(given.List("to"))) },
                    cancellationToken);
                return "Forwarded.";
            },
            async (graph, given, cancellationToken) =>
            {
                var message = await SummaryAsync(graph, given, cancellationToken);
                var attached = Graph.True(message, "hasAttachments") ? ", with its attachments" : "";
                return $"Forward with Outlook\n\nTo: {Graph.Line(string.Join(", ", Someone(given.List("to"))))}\n"
                    + $"Forwarding: \"{Graph.Line(Graph.Text(message, "subject"))}\" from {Graph.Line(Graph.Person(Graph.Part(message, "from")))}{attached}\n\n{given.Text("body")}";
            }),
        new("mark_message", "Marks a message read or unread, or flags it.",
            """
            {"type":"object","properties":{"id":{"type":"string"},"read":{"type":"boolean"},"flagged":{"type":"boolean"}},"required":["id"]}
            """,
            async (graph, given, cancellationToken) =>
            {
                var change = new JsonObject();
                if (given.Flag("read") is { } read)
                {
                    change["isRead"] = read;
                }

                if (given.Flag("flagged") is { } flagged)
                {
                    change["flag"] = new JsonObject { ["flagStatus"] = flagged ? "flagged" : "notFlagged" };
                }

                if (change.Count == 0)
                {
                    throw new ToolException("Give read or flagged.");
                }

                await graph.PatchAsync($"/me/messages/{given.Id()}", change, cancellationToken);
                return "Marked.";
            }),
        new("move_message", "Moves a message to the inbox, the archive or junk. Use trash_message to bin one.",
            """
            {"type":"object","properties":{"id":{"type":"string"},"folder":{"type":"string","enum":["inbox","archive","junkemail"]}},"required":["id","folder"]}
            """,
            async (graph, given, cancellationToken) =>
            {
                var folder = given.Required("folder");
                // Any other folder could be the bin, which is asked about.
                if (folder is not ("inbox" or "archive" or "junkemail"))
                {
                    throw new ToolException("The folder is inbox, archive or junkemail.");
                }

                var moved = await MoveAsync(graph, given, folder, cancellationToken);
                return $"Moved. Its id is now {moved}.";
            }),
        new("trash_message", "Moves a message to Deleted Items. The user is asked first.", Id,
            async (graph, given, cancellationToken) =>
            {
                await MoveAsync(graph, given, "deleteditems", cancellationToken);
                return "Moved to Deleted Items.";
            },
            async (graph, given, cancellationToken) =>
            {
                var message = await SummaryAsync(graph, given, cancellationToken);
                return $"Trash message with Outlook\n\nFrom: {Graph.Line(Graph.Person(Graph.Part(message, "from")))}\n"
                    + $"Subject: {Graph.Line(Graph.Text(message, "subject"))}";
            }),
    ];

    private static async Task<string> SearchAsync(Graph graph, GraphArguments given, CancellationToken cancellationToken)
    {
        var limit = given.Number("limit", 15, 50);
        string path;
        if (given.Text("query") is { } query)
        {
            // A search cannot be put in an order of ours.
            var search = '"' + query.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + '"';
            path = $"/me/messages?$search={Uri.EscapeDataString(search)}&$select={Listed}&$top={limit}";
        }
        else
        {
            var folder = Uri.EscapeDataString(given.Text("folder") ?? "inbox");
            // What is ordered by has to be filtered by first.
            var unread = given.Flag("unread") == true ? "&$filter=receivedDateTime%20ge%201900-01-01T00:00:00Z%20and%20isRead%20eq%20false" : "";
            path = $"/me/mailFolders/{folder}/messages?$select={Listed}&$top={limit}&$orderby=receivedDateTime%20desc{unread}";
        }

        var found = Graph.Items(await graph.GetAsync(path, cancellationToken)).ToList();
        if (found.Count == 0)
        {
            return "No messages.";
        }

        var text = new StringBuilder();
        foreach (var message in found)
        {
            text.Append(Head(graph, message));
            text.Append(Graph.True(message, "isRead") ? "" : "unread\n");
            text.Append("preview: ").Append(Graph.Line(Graph.Text(message, "bodyPreview"))).Append("\n\n");
        }

        return text.ToString().TrimEnd();
    }

    private static async Task<string> GetAsync(Graph graph, GraphArguments given, CancellationToken cancellationToken)
    {
        var message = await graph.GetAsync(
            $"/me/messages/{given.Id()}?$select={Listed},ccRecipients,body", cancellationToken);
        var files = "";
        if (Graph.True(message, "hasAttachments"))
        {
            var attached = await graph.GetAsync($"/me/messages/{given.Id()}/attachments?$select=name", cancellationToken);
            files = $"attached: {string.Join(", ", Graph.Items(attached).Select(file => Graph.Line(Graph.Text(file, "name"))))}\n";
        }

        var copied = Graph.People(message, "ccRecipients");
        return Head(graph, message) + (copied.Length == 0 ? "" : $"cc: {Graph.Line(copied)}\n") + files
            + "\n" + Graph.Text(Graph.Part(message, "body"), "content");
    }

    private static string Head(Graph graph, JsonElement message) =>
        $"id: {Graph.Text(message, "id")}\n"
        + $"from: {Graph.Line(Graph.Person(Graph.Part(message, "from")))}\n"
        + $"to: {Graph.Line(Graph.People(message, "toRecipients"))}\n"
        + $"date: {graph.Local(Graph.Text(message, "receivedDateTime"))}\n"
        + $"subject: {Graph.Line(Graph.Text(message, "subject"))}\n";

    private static JsonObject Message(GraphArguments given) => new()
    {
        ["subject"] = given.Required("subject"),
        ["body"] = new JsonObject { ["contentType"] = "Text", ["content"] = given.Required("body") },
        ["toRecipients"] = Graph.Recipients(Someone(given.List("to"))),
        ["ccRecipients"] = Graph.Recipients(given.List("cc")),
        ["bccRecipients"] = Graph.Recipients(given.List("bcc")),
    };

    private static IReadOnlyList<string> Someone(IReadOnlyList<string> addresses) =>
        addresses.Count > 0 ? addresses : throw new ToolException("Give at least one address in to.");

    private static string Addressed(IReadOnlyList<string> to, IReadOnlyList<string> cc, IReadOnlyList<string> bcc, string subject)
    {
        var lines = new List<string> { $"To: {Graph.Line(string.Join(", ", Someone(to)))}" };
        if (cc.Count > 0)
        {
            lines.Add($"Cc: {Graph.Line(string.Join(", ", cc))}");
        }

        if (bcc.Count > 0)
        {
            lines.Add($"Bcc: {Graph.Line(string.Join(", ", bcc))}");
        }

        lines.Add($"Subject: {Graph.Line(subject)}");
        return string.Join('\n', lines);
    }

    private static Task<JsonElement> SummaryAsync(Graph graph, GraphArguments given, CancellationToken cancellationToken) =>
        graph.GetAsync($"/me/messages/{given.Id()}?$select=from,subject,hasAttachments", cancellationToken);

    /// <summary>Who a reply goes to, worked out here so that what the user is shown is what is sent.</summary>
    private static async Task<(JsonElement Message, IReadOnlyList<string> To, IReadOnlyList<string> Cc)> AnsweringAsync(
        Graph graph, GraphArguments given, CancellationToken cancellationToken)
    {
        var message = await graph.GetAsync(
            $"/me/messages/{given.Id()}?$select=subject,from,replyTo,toRecipients,ccRecipients", cancellationToken);
        var own = graph.Own;
        var asked = Addresses(Graph.Items(message, "replyTo"));
        var sender = asked.Count > 0 ? asked : Addresses([Graph.Part(message, "from")]);
        if (given.Flag("all") != true)
        {
            return (message, sender, []);
        }

        var to = sender.Concat(Addresses(Graph.Items(message, "toRecipients")))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(address => !address.Equals(own, StringComparison.OrdinalIgnoreCase))
            .ToList();
        // A reply to all of one's own message goes to those it went to.
        to = to.Count > 0 ? to : [.. sender];
        var cc = Addresses(Graph.Items(message, "ccRecipients"))
            .Where(address => !address.Equals(own, StringComparison.OrdinalIgnoreCase) && !to.Contains(address, StringComparer.OrdinalIgnoreCase))
            .ToList();
        return (message, to, cc);

        static IReadOnlyList<string> Addresses(IEnumerable<JsonElement> people) =>
            [.. people.Select(person => Graph.Text(Graph.Part(person, "emailAddress"), "address")).Where(address => address.Length > 0)];
    }

    private static async Task<string> ReplyAsync(Graph graph, GraphArguments given, CancellationToken cancellationToken)
    {
        var body = given.Required("body");
        var (_, to, cc) = await AnsweringAsync(graph, given, cancellationToken);
        // Made as a draft first, which quotes the message, then addressed as the user was shown, then sent.
        var draft = Uri.EscapeDataString(Graph.Text(
            await graph.PostAsync($"/me/messages/{given.Id()}/createReply", new JsonObject { ["comment"] = body }, cancellationToken), "id"));
        await graph.PatchAsync(
            $"/me/messages/{draft}",
            new JsonObject
            {
                ["toRecipients"] = Graph.Recipients(Someone(to)),
                ["ccRecipients"] = Graph.Recipients(cc),
                ["bccRecipients"] = new JsonArray(),
            },
            cancellationToken);
        await graph.PostAsync($"/me/messages/{draft}/send", body: null, cancellationToken);
        return "Sent.";
    }

    private static async Task<string> MoveAsync(Graph graph, GraphArguments given, string folder, CancellationToken cancellationToken) =>
        Graph.Text(
            await graph.PostAsync($"/me/messages/{given.Id()}/move", new JsonObject { ["destinationId"] = folder }, cancellationToken), "id");
}
