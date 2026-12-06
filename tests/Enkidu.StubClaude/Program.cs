using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

// Stands in for the claude program in tests. What it does is named on the first line of the system prompt file.
var promptFile = args[Array.IndexOf(args, "--system-prompt-file") + 1];
var prompt = File.ReadAllText(promptFile);
var script = prompt.Split('\n')[0].Trim();

var frames = new List<string>();
while (Console.In.ReadLine() is { } line)
{
    frames.Add(line);
}

// What it was given, for the test to look at: the working folder is the test's own.
var environment = new JsonObject();
foreach (System.Collections.DictionaryEntry variable in Environment.GetEnvironmentVariables())
{
    var name = (string)variable.Key;
    if (name.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase) || name.StartsWith("ANTHROPIC", StringComparison.OrdinalIgnoreCase) || name.StartsWith("DISABLE_", StringComparison.Ordinal))
    {
        environment[name] = (string?)variable.Value;
    }
}

File.WriteAllText(
    "stub-record.json",
    new JsonObject
    {
        ["pid"] = Environment.ProcessId,
        ["args"] = new JsonArray(args.Select(argument => (JsonNode?)argument).ToArray()),
        ["prompt"] = prompt,
        ["frames"] = new JsonArray(frames.Select(frame => (JsonNode?)JsonNode.Parse(frame)).ToArray()),
        ["environment"] = environment,
    }.ToJsonString());

static void Send(string json) => Console.Out.WriteLine(json);

static void Stream(object ev) => Send(JsonSerializer.Serialize(new { type = "stream_event", @event = ev }));

static void Delta(string text) => Stream(new { type = "content_block_delta", index = 0, delta = new { type = "text_delta", text } });

static void Fail(int? status, string words, int exitCode)
{
    Send(JsonSerializer.Serialize(new { type = "assistant", message = new { model = "<synthetic>", role = "assistant", content = new[] { new { type = "text", text = words } } } }));
    Send(JsonSerializer.Serialize(new { type = "result", subtype = "success", is_error = true, terminal_reason = "api_error", api_error_status = status, result = words }));
    Environment.Exit(exitCode);
}

static void Reply(string stopReason, params string[] texts)
{
    Send("""{"type":"system","subtype":"init","model":"stub"}""");
    Stream(new { type = "message_start", message = new { usage = new { input_tokens = 1 } } });
    foreach (var text in texts)
    {
        Delta(text);
    }

    Stream(new
    {
        type = "message_delta",
        delta = new { stop_reason = stopReason },
        usage = new { input_tokens = 10, cache_creation_input_tokens = 20, cache_read_input_tokens = 30, output_tokens = 5 },
    });
    Stream(new { type = "message_stop" });
}

switch (script)
{
    // Also what any other first line gets, as a service that runs a chat starts its prompt with its own words.
    case "reply":
    default:
        Reply("end_turn", "Hello", " world");
        // The real program lingers after its reply, and a test must see that Enkidu does not wait for it.
        Thread.Sleep(TimeSpan.FromSeconds(60));
        break;
    case "maxtokens":
        Reply("max_tokens", "Cut");
        Thread.Sleep(TimeSpan.FromSeconds(60));
        break;
    case "noise":
        Console.Out.WriteLine("not json at all");
        Console.Out.WriteLine("[1,2]");
        Reply("end_turn", "Fine");
        Thread.Sleep(TimeSpan.FromSeconds(60));
        break;
    case "signedout":
        Fail(null, "Not logged in · Please run /login", 1);
        break;
    case "ratelimited":
        Fail(429, "You've hit your limit", 1);
        break;
    case "rejected":
        Fail(400, "prompt is too long", 1);
        break;
    case "overloaded":
        Fail(529, "Overloaded", 1);
        break;
    case "failedquietly":
        Console.Error.WriteLine("boom");
        Environment.Exit(3);
        break;
    case "silent":
        Thread.Sleep(TimeSpan.FromSeconds(60));
        break;
    case "linger":
        Send("""{"type":"system","subtype":"init","model":"stub"}""");
        Delta("Working");
        Thread.Sleep(TimeSpan.FromSeconds(60));
        break;
}
