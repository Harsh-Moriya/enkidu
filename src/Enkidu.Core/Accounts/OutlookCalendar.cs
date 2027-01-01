using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Accounts;

/// <summary>The tools for the account's calendar.</summary>
internal static class OutlookCalendar
{
    private const string Listed = "id,subject,start,end,isAllDay,location,organizer,isOrganizer,attendees";

    private const string Id = """{"type":"object","properties":{"id":{"type":"string","description":"The event's id."}},"required":["id"]}""";

    // What an event is made and changed with.
    private const string Fields = """
        "subject":{"type":"string"},
        "start":{"type":"string","description":"Like 2027-03-01T15:00 in the user's time, or with an offset; a date alone for an all-day event."},
        "end":{"type":"string","description":"Like start; for an all-day event, the last day it covers."},
        "allDay":{"type":"boolean"},
        "location":{"type":"string"},
        "description":{"type":"string","description":"Plain text."},
        "attendees":{"type":"array","items":{"type":"string"},"description":"Email addresses of people to invite."}
        """;

    public static IReadOnlyList<GraphTool> Tools { get; } =
    [
        new("list_events", "Lists the events between two times, earliest first, each occurrence of a repeating one included.",
            """
            {"type":"object","properties":{
              "from":{"type":"string","description":"Like 2027-03-01 or 2027-03-01T09:00, in the user's time."},
              "to":{"type":"string"},
              "limit":{"type":"integer","description":"How many, at most 100; 50 if left out."}},
             "required":["from","to"]}
            """,
            ListAsync),
        new("get_event", "Reads one event.", Id,
            async (graph, given, cancellationToken) =>
            {
                var found = await graph.GetAsync($"/me/events/{given.Id()}?$select={Listed},body,responseStatus", cancellationToken);
                var answered = Graph.Text(Graph.Part(found, "responseStatus"), "response");
                return Described(found) + (answered.Length == 0 ? "" : $"your answer: {answered}\n")
                    + "\n" + Graph.Text(Graph.Part(found, "body"), "content");
            }),
        new("create_event", "Makes an event. With attendees they are sent invitations, and the user is asked first.",
            $$"""{"type":"object","properties":{{{Fields}}},"required":["subject","start","end"]}""",
            async (graph, given, cancellationToken) =>
            {
                var made = Event(graph, given);
                if (made["subject"] is null || made["start"] is null || made["end"] is null)
                {
                    throw new ToolException("Give subject, start and end.");
                }

                var created = await graph.PostAsync("/me/events", made, cancellationToken);
                return $"Made, id {Graph.Text(created, "id")}.";
            },
            (_, given, _) => Task.FromResult(given.List("attendees").Count == 0
                ? null
                : $"Create event with Outlook Calendar\n\nInvitations go to: {Graph.Line(string.Join(", ", given.List("attendees")))}\n{Changes(given, "Subject")}")),
        new("update_event", "Changes an event; only what is given changes. Where others are invited the user is asked first.",
            $$"""{"type":"object","properties":{"id":{"type":"string"},{{Fields}}},"required":["id"]}""",
            async (graph, given, cancellationToken) =>
            {
                var change = Event(graph, given);
                if (change.Count == 0)
                {
                    throw new ToolException("Give what to change.");
                }

                await graph.PatchAsync($"/me/events/{given.Id()}", change, cancellationToken);
                return "Changed.";
            },
            async (graph, given, cancellationToken) =>
            {
                var found = await FindAsync(graph, given, cancellationToken);
                var adding = given.List("attendees");
                // Someone else's meeting, with no one added, changes only in this calendar.
                var told = adding.Union(Graph.True(found, "isOrganizer") || adding.Count > 0 ? Invited(found) : [], StringComparer.OrdinalIgnoreCase).ToList();
                return told.Count == 0
                    ? null
                    : $"Update event with Outlook Calendar\n\nSent to: {Graph.Line(string.Join(", ", told))}\n"
                        + $"Event: {Graph.Line(Graph.Text(found, "subject"))}\n{Changes(given, "New subject")}";
            }),
        new("delete_event", "Deletes an event, and cancels it where others are invited. The user is asked first.", Id,
            async (graph, given, cancellationToken) =>
            {
                await graph.DeleteAsync($"/me/events/{given.Id()}", cancellationToken);
                return "Deleted.";
            },
            async (graph, given, cancellationToken) =>
            {
                var found = await FindAsync(graph, given, cancellationToken);
                var invited = Invited(found);
                var cancelled = Graph.True(found, "isOrganizer") && invited.Count > 0
                    ? $"Cancellations go to: {Graph.Line(string.Join(", ", invited))}\n"
                    : "";
                return $"Delete event with Outlook Calendar\n\n{cancelled}Event: {Graph.Line(Graph.Text(found, "subject"))}\n{When(found)}";
            }),
        new("respond_to_event", "Accepts or declines an invitation, and tells the organizer. The user is asked first.",
            """
            {"type":"object","properties":{
              "id":{"type":"string"},
              "response":{"type":"string","enum":["accept","decline","tentative"]},
              "comment":{"type":"string","description":"Sent with the answer."}},
             "required":["id","response"]}
            """,
            async (graph, given, cancellationToken) =>
            {
                await graph.PostAsync(
                    $"/me/events/{given.Id()}/{Response(given)}",
                    new JsonObject { ["comment"] = given.Text("comment") ?? "", ["sendResponse"] = true },
                    cancellationToken);
                return "Answered.";
            },
            async (graph, given, cancellationToken) =>
            {
                var response = Response(given);
                var found = await FindAsync(graph, given, cancellationToken);
                return $"Respond to event with Outlook Calendar\n\nTo: {Graph.Line(Graph.Person(Graph.Part(found, "organizer")))}\n"
                    + $"Answer: {(response == "tentativelyAccept" ? "maybe" : response)}\n"
                    + $"Event: {Graph.Line(Graph.Text(found, "subject"))}\n{When(found)}"
                    + (given.Text("comment") is { } comment ? $"\n\n{comment}" : "");
            }),
    ];

    private static async Task<string> ListAsync(Graph graph, GraphArguments given, CancellationToken cancellationToken)
    {
        var from = Uri.EscapeDataString(Universal(graph, given.Required("from")));
        var to = Uri.EscapeDataString(Universal(graph, given.Required("to")));
        var found = await graph.GetAsync(
            $"/me/calendarView?startDateTime={from}&endDateTime={to}&$select={Listed}&$orderby=start/dateTime&$top={given.Number("limit", 50, 100)}",
            cancellationToken);
        var text = string.Join('\n', Graph.Items(found).Select(Described));
        return text.Length == 0 ? "No events." : text.TrimEnd();
    }

    private static string Described(JsonElement found)
    {
        var text = new StringBuilder($"id: {Graph.Text(found, "id")}\nsubject: {Graph.Line(Graph.Text(found, "subject"))}\n{When(found)}\n");
        if (Graph.Text(Graph.Part(found, "location"), "displayName") is { Length: > 0 } place)
        {
            text.Append("where: ").Append(Graph.Line(place)).Append('\n');
        }

        if (Invited(found) is { Count: > 0 } invited)
        {
            text.Append("organizer: ").Append(Graph.Line(Graph.Person(Graph.Part(found, "organizer")))).Append('\n');
            text.Append("invited: ").Append(Graph.Line(string.Join(", ", invited))).Append('\n');
        }

        return text.ToString();
    }

    // Graph gives these in the zone asked for, which is the user's.
    private static string When(JsonElement found)
    {
        var start = Graph.Text(Graph.Part(found, "start"), "dateTime");
        var end = Graph.Text(Graph.Part(found, "end"), "dateTime");
        if (!DateTime.TryParse(start, CultureInfo.InvariantCulture, out var from) || !DateTime.TryParse(end, CultureInfo.InvariantCulture, out var until))
        {
            return $"when: {start} to {end}";
        }

        if (Graph.True(found, "isAllDay"))
        {
            var last = until.AddDays(-1);
            return last > from ? $"when: {Day(from)} to {Day(last)}, all day" : $"when: {Day(from)}, all day";
        }

        return $"when: {Day(from)} {from:HH:mm} to {(until.Date == from.Date ? "" : Day(until) + " ")}{until:HH:mm}";
    }

    private static string Day(DateTime day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static IReadOnlyList<string> Invited(JsonElement found) =>
        [.. Graph.Items(found, "attendees").Select(Graph.Person).Where(person => person.Length > 0)];

    private static Task<JsonElement> FindAsync(Graph graph, GraphArguments given, CancellationToken cancellationToken) =>
        graph.GetAsync($"/me/events/{given.Id()}?$select={Listed}", cancellationToken);

    private static string Response(GraphArguments given) => given.Required("response") switch
    {
        "accept" => "accept",
        "decline" => "decline",
        "tentative" => "tentativelyAccept",
        _ => throw new ToolException("The response is accept, decline or tentative."),
    };

    // What a call sets, as the user reads it.
    private static string Changes(GraphArguments given, string named)
    {
        var lines = new List<string>();
        foreach (var (name, label) in new[] { ("subject", named), ("start", "Starts"), ("end", "Ends"), ("location", "Where") })
        {
            if (given.Text(name) is { } value)
            {
                lines.Add($"{label}: {Graph.Line(value)}");
            }
        }

        return string.Join('\n', lines) + (given.Text("description") is { } description ? $"\n\n{description}" : "");
    }

    private static JsonObject Event(Graph graph, GraphArguments given)
    {
        var made = new JsonObject();
        if (given.Text("subject") is { } subject)
        {
            made["subject"] = subject;
        }

        var allDay = given.Flag("allDay") ?? (given.Text("start") is { Length: 10 });
        foreach (var name in new[] { "start", "end" })
        {
            if (given.Text(name) is not { } value)
            {
                continue;
            }

            // A whole day is a date where the user is, and ends where the next one begins.
            made[name] = allDay
                ? new JsonObject { ["dateTime"] = $"{Day(Date(value).AddDays(name == "end" ? 1 : 0))}T00:00:00", ["timeZone"] = graph.Zone.Id }
                : new JsonObject { ["dateTime"] = Universal(graph, value).TrimEnd('Z'), ["timeZone"] = "UTC" };
        }

        if (made.ContainsKey("start") || given.Flag("allDay") is not null)
        {
            made["isAllDay"] = allDay;
        }

        if (given.Text("location") is { } location)
        {
            made["location"] = new JsonObject { ["displayName"] = location };
        }

        if (given.Text("description") is { } description)
        {
            made["body"] = new JsonObject { ["contentType"] = "Text", ["content"] = description };
        }

        if (given.List("attendees") is { Count: > 0 } attendees)
        {
            var invited = Graph.Recipients(attendees);
            foreach (var one in invited)
            {
                one!["type"] = "required";
            }

            made["attendees"] = invited;
        }

        return made;
    }

    private static DateTime Date(string value) =>
        DateTime.TryParse(value, CultureInfo.InvariantCulture, out var date) ? date.Date : throw new ToolException($"{value} is not a date.");

    // A time with no offset is the user's.
    private static string Universal(Graph graph, string value)
    {
        if (!DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var time))
        {
            throw new ToolException($"{value} is not a time.");
        }

        if (time.Kind == DateTimeKind.Unspecified)
        {
            if (graph.Zone.IsInvalidTime(time))
            {
                throw new ToolException($"{value} does not exist where the user is, as the clocks go forward over it.");
            }

            time = TimeZoneInfo.ConvertTimeToUtc(time, graph.Zone);
        }

        return time.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
    }
}
