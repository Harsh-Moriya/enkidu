using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Accounts;

/// <summary>A tool that Enkidu serves for a Microsoft account.</summary>
/// <param name="Parameters">The JSON schema of its arguments.</param>
/// <param name="Run">Does it, and gives what the model reads.</param>
/// <param name="Question">
/// What the user is asked before it runs, or null for a call that sends nothing to anyone and removes nothing. Null where the
/// tool never asks.
/// </param>
internal sealed record GraphTool(
    string Name,
    string Description,
    string Parameters,
    Func<Graph, GraphArguments, CancellationToken, Task<string>> Run,
    Func<Graph, GraphArguments, CancellationToken, Task<string?>>? Question = null);

/// <summary>Calls to Microsoft Graph, with the account's token on each.</summary>
/// <param name="zone">The user's time zone, which times are given and read in.</param>
/// <param name="own">
/// The address the account was signed in with. Asking Graph for it would take a right that nothing else needs.
/// </param>
internal sealed class Graph(HttpClient calls, string root, Func<TimeZoneInfo> zone, Func<string?> own)
{
    public TimeZoneInfo Zone => zone();

    public string? Own => own();

    public Task<JsonElement> GetAsync(string path, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Get, path, body: null, cancellationToken);

    public Task<JsonElement> PostAsync(string path, JsonNode? body, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Post, path, body, cancellationToken);

    public Task<JsonElement> PatchAsync(string path, JsonNode body, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Patch, path, body, cancellationToken);

    public Task DeleteAsync(string path, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Delete, path, body: null, cancellationToken);

    /// <summary>A moment that Graph gave, as the user reads it.</summary>
    public string Local(string moment) =>
        DateTimeOffset.TryParse(moment, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? TimeZoneInfo.ConvertTime(parsed, Zone).ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture)
            : moment;

    public static string Text(JsonElement of, string name) =>
        of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : "";

    public static bool True(JsonElement of, string name) =>
        of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    public static JsonElement Part(JsonElement of, string name) =>
        of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out var value) ? value : default;

    public static IEnumerable<JsonElement> Items(JsonElement of, string name = "value") =>
        Part(of, name) is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray() : [];

    /// <summary>The address of someone as Graph gives them, with their name where it says more.</summary>
    public static string Person(JsonElement of)
    {
        var email = Part(of, "emailAddress");
        var (name, address) = (Text(email, "name"), Text(email, "address"));
        return name.Length == 0 || name == address ? address : $"{name} <{address}>";
    }

    public static string People(JsonElement of, string name) => string.Join(", ", Items(of, name).Select(Person));

    /// <summary>Addresses as Graph takes them.</summary>
    public static JsonArray Recipients(IEnumerable<string> addresses) =>
        [.. addresses.Select(address => new JsonObject { ["emailAddress"] = new JsonObject { ["address"] = address } })];

    /// <summary>A piece of a question that the user reads on one line, which nothing in it can break into further lines.</summary>
    public static string Line(string text) => string.Join(' ', text.Split(['\r', '\n', '\t', '\u2028', '\u2029', '\u0085', '\v', '\f']));

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, JsonNode? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, root + path);
        request.Headers.TryAddWithoutValidation("Prefer", $"outlook.body-content-type=\"text\", outlook.timezone=\"{Zone.Id}\"");
        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }

        using var answered = await calls.SendAsync(request, cancellationToken);
        var text = await answered.Content.ReadAsStringAsync(cancellationToken);
        if (answered.IsSuccessStatusCode)
        {
            return text.Length == 0 ? default : JsonElement.Parse(text);
        }

        throw new ToolException($"Microsoft refused: {Reason(text, answered.StatusCode)}");
    }

    private static string Reason(string text, HttpStatusCode status)
    {
        try
        {
            if (Text(Part(JsonElement.Parse(text), "error"), "message") is { Length: > 0 } message)
            {
                return message;
            }
        }
        catch (JsonException)
        {
        }

        return $"status {(int)status}.";
    }
}

/// <summary>What the model called a tool with.</summary>
internal sealed class GraphArguments(IReadOnlyDictionary<string, JsonElement> given)
{
    public string? Text(string name) =>
        given.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text
            : null;

    public string Required(string name) => Text(name) ?? throw new ToolException($"Give {name}.");

    /// <summary>The id of something, as a part of a path.</summary>
    public string Id(string name = "id")
    {
        var id = Required(name);
        // Dots alone would be a step up the path, escaped or not.
        return id.Trim('.').Length == 0 ? throw new ToolException($"{name} is not an id.") : Uri.EscapeDataString(id);
    }

    public IReadOnlyList<string> List(string name) =>
        !given.TryGetValue(name, out var value) ? []
        : value.ValueKind == JsonValueKind.Array
            ? [.. value.EnumerateArray().Where(one => one.ValueKind == JsonValueKind.String).Select(one => one.GetString()!.Trim()).Where(one => one.Length > 0)]
        : Text(name) is { } one ? [one] : [];

    public bool? Flag(string name) =>
        given.TryGetValue(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;

    public int Number(string name, int otherwise, int most) =>
        given.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? Math.Clamp(number, 1, most)
            : otherwise;
}
