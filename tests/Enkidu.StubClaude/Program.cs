using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

// Stands in for the claude program in tests. What it does is named on the first line of the system prompt file, or by a
// user message that starts with "script:" when the prompt is the service's own. A program run as a job, which is told where
// to ask its permission questions, is given its prompt as plain text, and the script is the prompt's first line.
var job = args.Contains("--permission-prompt-tool");
var prompt = job ? "" : File.ReadAllText(args[Array.IndexOf(args, "--system-prompt-file") + 1]);

// A job is given its prompt on its input. A reply is given the conversation as a session file to resume, and nothing there.
var input = Console.In.ReadToEnd();
var jobPrompt = job ? input : "";
var history = job ? [] : File.ReadLines(args[Array.IndexOf(args, "--resume") + 1]).Select(line => JsonNode.Parse(line)!).ToList();

// The words of the first user message that start with "script:", if any. A message opens with a line saying when it was sent.
var asked = job
    ? jobPrompt.Split('\n')[0].Trim() is ['s', 'c', 'r', 'i', 'p', 't', ':', ..] first ? first["script:".Length..].Trim() : null
    : history
        .SelectMany(turn => turn["message"]?["content"]?.AsArray() ?? [])
        .Select(block => block?["text"]?.GetValue<string>())
        .Select(text => text?.StartsWith("[Sent ", StringComparison.Ordinal) == true ? text[(text.IndexOf('\n') + 1)..] : text)
        .FirstOrDefault(text => text?.StartsWith("script:", StringComparison.Ordinal) == true)?["script:".Length..].Trim();
var scriptWords = (asked ?? prompt.Split('\n')[0].Trim()).Split(' ', 2);
var script = scriptWords[0];
var scriptArgument = scriptWords.Length > 1 ? scriptWords[1] : "";

var mcpConfig = args.Contains("--mcp-config") ? JsonNode.Parse(File.ReadAllText(args[Array.IndexOf(args, "--mcp-config") + 1])) : null;

// What it was given, for the test to look at: the working folder is the test's own.
var environment = new JsonObject();
foreach (System.Collections.DictionaryEntry variable in Environment.GetEnvironmentVariables())
{
    var name = (string)variable.Key;
    if (name.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase) || name.StartsWith("ANTHROPIC", StringComparison.OrdinalIgnoreCase) || name.StartsWith("DISABLE_", StringComparison.Ordinal) || name.StartsWith("MCP_TOOL", StringComparison.Ordinal))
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
        ["input"] = input,
        ["jobPrompt"] = jobPrompt,
        ["folder"] = Directory.GetCurrentDirectory(),
        ["history"] = new JsonArray(history.Select(turn => (JsonNode?)turn.DeepClone()).ToArray()),
        ["environment"] = environment,
        ["mcpConfig"] = mcpConfig?.DeepClone(),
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

static void Finish(string stopReason)
{
    Stream(new
    {
        type = "message_delta",
        delta = new { stop_reason = stopReason },
        usage = new { input_tokens = 10, cache_creation_input_tokens = 20, cache_read_input_tokens = 30, output_tokens = 5 },
    });
    Stream(new { type = "message_stop" });
}

static void Reply(string stopReason, params string[] texts)
{
    Send("""{"type":"system","subtype":"init","model":"stub"}""");
    Stream(new { type = "message_start", message = new { usage = new { input_tokens = 1 } } });
    foreach (var text in texts)
    {
        Delta(text);
    }

    Finish(stopReason);
}

// The program sends each content block as its own assistant frame, whole, before the message is over.
static void ToolUse(string id, string name, string input) => Send(new JsonObject
{
    ["type"] = "assistant",
    ["message"] = new JsonObject
    {
        ["role"] = "assistant",
        ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["id"] = id, ["name"] = name, ["input"] = JsonNode.Parse(input) }),
    },
}.ToJsonString());

static void Words(string text) => Send(new JsonObject
{
    ["type"] = "assistant",
    ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) },
}.ToJsonString());

static void ToolResult(string id, string content, bool failed) => Send(new JsonObject
{
    ["type"] = "user",
    ["message"] = new JsonObject
    {
        ["role"] = "user",
        ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = id, ["content"] = content, ["is_error"] = failed }),
    },
}.ToJsonString());

static void Result(string subtype, bool failed, string words, double cost) => Send(new JsonObject
{
    ["type"] = "result",
    ["subtype"] = subtype,
    ["is_error"] = failed,
    ["result"] = words,
    ["total_cost_usd"] = cost,
    ["usage"] = new JsonObject { ["input_tokens"] = 10, ["cache_creation_input_tokens"] = 20, ["cache_read_input_tokens"] = 30, ["output_tokens"] = 5 },
}.ToJsonString());

const string JobInit = """{"type":"system","subtype":"init","model":"stub","mcp_servers":[{"name":"enkidu","status":"connected"}]}""";

static string Lines(IEnumerable<string> lines) => string.Join(",", lines);

static async Task<JsonNode?> Rpc(HttpClient http, Uri endpoint, string token, string method, JsonNode? parameters, int? id)
{
    using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
    {
        Content = new StringContent(
            new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters }.ToJsonString(),
            Encoding.UTF8,
            "application/json"),
    };
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
    using var response = await http.SendAsync(request);
    var body = await response.Content.ReadAsStringAsync();
    if (id is null || !response.IsSuccessStatusCode)
    {
        return null;
    }

    // The answer is a JSON body or one event of a stream.
    var json = response.Content.Headers.ContentType?.MediaType == "text/event-stream"
        ? string.Join("", body.Split('\n').Where(row => row.StartsWith("data:", StringComparison.Ordinal)).Select(row => row[5..].Trim()))
        : body;
    return JsonNode.Parse(json);
}

switch (script)
{
    case "jobok":
        Send(JobInit);
        Words("I will write the file.");
        ToolUse("toolu_job1", "Write", """{"file_path":"a.txt","content":"hi"}""");
        ToolResult("toolu_job1", "File created", false);
        Words("All done.");
        Result("success", false, "All done.", 0.0123);
        break;
    case "jobecho":
        // Everything a job writes into its chat carries what it was told to echo.
        Send(JobInit);
        Words($"Reading {scriptArgument}.");
        ToolUse("toolu_job1", "Read", new JsonObject { ["file_path"] = scriptArgument }.ToJsonString());
        ToolResult("toolu_job1", $"The file says {scriptArgument}", false);
        Result("success", false, $"It says {scriptArgument}.", 0.001);
        break;
    case "jobask":
    {
        // Asks permission the way the real program does, once for the call, and again if it was declined.
        Send(JobInit);
        ToolUse("toolu_job1", "Write", """{"file_path":"a.txt","content":"hi"}""");
        var address = new Uri(mcpConfig!["mcpServers"]!["enkidu"]!["url"]!.GetValue<string>());
        var token = mcpConfig["mcpServers"]!["enkidu"]!["headers"]!["Authorization"]!.GetValue<string>()["Bearer ".Length..];
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        await Rpc(http, address, token, "initialize", new JsonObject
        {
            ["protocolVersion"] = "2025-06-18",
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "stub", ["version"] = "0" },
        }, 1);
        await Rpc(http, address, token, "notifications/initialized", null, null);
        var answers = new List<string>();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var called = await Rpc(
                http,
                address,
                token,
                "tools/call",
                new JsonObject
                {
                    ["name"] = "approve",
                    ["arguments"] = new JsonObject
                    {
                        ["tool_name"] = "Write",
                        ["input"] = new JsonObject { ["file_path"] = "a.txt", ["content"] = "hi" },
                        ["tool_use_id"] = "toolu_job1",
                    },
                },
                2 + attempt);
            var decision = JsonNode.Parse(called!["result"]!["content"]![0]!["text"]!.GetValue<string>())!;
            answers.Add(decision["behavior"]!.GetValue<string>() + (decision["message"] is { } message ? $" ({message.GetValue<string>()})" : ""));
            if (decision["behavior"]!.GetValue<string>() == "allow")
            {
                ToolResult("toolu_job1", "File created", false);
                break;
            }

            ToolResult("toolu_job1", decision["message"]!.GetValue<string>(), true);
        }

        var said = string.Join("; ", answers);
        Words(said);
        Result("success", false, said, 0.002);
        break;
    }
    case "jobfail":
        Send(JobInit);
        Fail(429, "You've hit your limit", 1);
        break;
    case "jobbudget":
        Send(JobInit);
        Words("Working.");
        Result("error_max_budget_usd", true, "", 0.52);
        break;
    case "jobnoresult":
        Console.Error.WriteLine("boom");
        Environment.Exit(3);
        break;
    case "jobhang":
        Send(JobInit);
        Thread.Sleep(TimeSpan.FromSeconds(60));
        break;
    case "jobunreachable":
        Send("""{"type":"system","subtype":"init","model":"stub","mcp_servers":[{"name":"enkidu","status":"failed"}]}""");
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
    case "toolsunreachable":
    case "toolsneedauth":
        Send(new JsonObject
        {
            ["type"] = "system",
            ["subtype"] = "init",
            ["model"] = "stub",
            ["mcp_servers"] = new JsonArray(new JsonObject { ["name"] = "enkidu", ["status"] = script == "toolsneedauth" ? "needs-auth" : "failed" }),
        }.ToJsonString());
        Delta("I have no tools.");
        Finish("end_turn");
        break;
    case "toolcall":
        Send("""{"type":"system","subtype":"init","model":"stub","mcp_servers":[{"name":"enkidu","status":"connected"}]}""");
        Stream(new { type = "message_start", message = new { usage = new { input_tokens = 1 } } });
        Delta("Let me look.");
        ToolUse("toolu_01", "mcp__enkidu__read_file", """{"path":"a.txt"}""");
        ToolUse("toolu_01", "mcp__enkidu__read_file", """{"path":"a.txt"}""");
        ToolUse("toolu_02", "mcp__enkidu__web_fetch", "{}");
        Finish("tool_use");
        Thread.Sleep(TimeSpan.FromSeconds(60));
        break;
    case "toolloop":
        // The first run asks for the file named after the script; the run that follows its result says what it was.
        var result = history[^1]["message"]?["content"]?.AsArray().FirstOrDefault(block => block?["type"]?.GetValue<string>() == "tool_result");
        if (result is null)
        {
            Send("""{"type":"system","subtype":"init","model":"stub"}""");
            Stream(new { type = "message_start", message = new { usage = new { input_tokens = 1 } } });
            ToolUse("toolu_loop", "mcp__enkidu__read_file", new JsonObject { ["path"] = scriptArgument }.ToJsonString());
            Finish("tool_use");
        }
        else
        {
            var content = result["content"];
            var text = content is JsonArray parts ? parts[0]!["text"]!.GetValue<string>() : content!.GetValue<string>();
            Reply("end_turn", $"The file said: {text}");
        }

        Thread.Sleep(TimeSpan.FromSeconds(60));
        break;
    case "mcp":
    {
        // Asks the endpoint the way the real program does, and says what it was told.
        var address = new Uri(mcpConfig!["mcpServers"]!["enkidu"]!["url"]!.GetValue<string>());
        var token = mcpConfig["mcpServers"]!["enkidu"]!["headers"]!["Authorization"]!.GetValue<string>()["Bearer ".Length..];
        using var http = new HttpClient();
        await Rpc(http, address, token, "initialize", new JsonObject
        {
            ["protocolVersion"] = "2025-06-18",
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "stub", ["version"] = "0" },
        }, 1);
        await Rpc(http, address, token, "notifications/initialized", null, null);
        var list = await Rpc(http, address, token, "tools/list", new JsonObject(), 2);
        var tools = list!["result"]!["tools"]!.AsArray();
        var called = await Rpc(
            http,
            address,
            token,
            "tools/call",
            new JsonObject { ["name"] = "read_file", ["arguments"] = new JsonObject { ["path"] = "x" } },
            3);
        var other = await http.GetAsync(new Uri(address, "/v1/status"));
        var wrong = await Rpc(http, address, "not-a-token", "tools/list", new JsonObject(), 4);
        Reply(
            "end_turn",
            $"tools={Lines(tools.Select(tool => tool!["name"]!.GetValue<string>()))};"
            + $"schema={tools[0]!["inputSchema"]!["type"]!.GetValue<string>()};"
            + $"callError={called!["result"]!["isError"]};"
            + $"api={(int)other.StatusCode};"
            + $"wrong={(wrong is null ? "none" : "answered")}");
        Thread.Sleep(TimeSpan.FromSeconds(60));
        break;
    }

    // Also what any other script gets, as a service that runs a chat starts its prompt with its own words.
    default:
        Reply("end_turn", "Hello", " world");
        // The real program lingers after its reply, and a test must see that Enkidu does not wait for it.
        Thread.Sleep(TimeSpan.FromSeconds(60));
        break;
}
