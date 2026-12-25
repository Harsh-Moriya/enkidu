using System.Diagnostics;
using System.Text.Json.Nodes;
using Enkidu.Contracts;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tests;

/// <summary>Runs the model against a stand-in for the claude program, which does what the first line of the system prompt says.</summary>
public sealed class ClaudeCodeModelTests : IDisposable
{
    private static readonly string Stub = Path.Combine(
        AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Enkidu.StubClaude.exe" : "Enkidu.StubClaude");

    private readonly ToolSchemas _schemas = new();

    private readonly string _state = Directory.CreateTempSubdirectory("enkidu-claude-").FullName;

    public void Dispose() => Directory.Delete(_state, recursive: true);

    [Fact]
    public async Task A_reply_streams_its_text_and_ends_without_waiting_for_the_program_to_exit()
    {
        var clock = Stopwatch.StartNew();

        var outputs = await ReplyAsync(Model(), Request("reply"));

        Assert.Equal(["Hello", " world"], outputs.OfType<ReplyText>().Select(piece => piece.Text));
        var end = Assert.IsType<ReplyEnd>(outputs[^1]);
        Assert.Equal("stop", end.FinishReason);
        // Input is what was sent and what was read from or written to the cache; no price is claimed, only a list-price estimate.
        Assert.Equal(new ModelUsage(60, 5, null, 30, 6.55e-6), end.Usage);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), "The program lingers for a minute, and Enkidu must not wait for it.");
        await AssertStoppedAsync(Record()["pid"]!.GetValue<int>());
    }

    [Fact]
    public async Task The_program_is_started_alone_in_a_folder_of_its_own_with_nothing_of_the_users_setup()
    {
        await ReplyAsync(Model(), Request("reply", model: "sonnet"));

        var record = Record();
        string[] arguments = [.. record["args"]!.AsArray().Select(argument => argument!.GetValue<string>())];
        Assert.Equal("sonnet", arguments[Array.IndexOf(arguments, "--model") + 1]);
        Assert.Equal("", arguments[Array.IndexOf(arguments, "--tools") + 1]);
        Assert.Equal("", arguments[Array.IndexOf(arguments, "--setting-sources") + 1]);
        Assert.Equal("1", arguments[Array.IndexOf(arguments, "--max-turns") + 1]);
        Assert.Contains("--strict-mcp-config", arguments);
        Assert.Contains("--no-session-persistence", arguments);
        Assert.Equal("1", record["environment"]!["DISABLE_AUTO_COMPACT"]!.GetValue<string>());
        Assert.Equal("0", record["environment"]!["CLAUDE_CODE_MAX_RETRIES"]!.GetValue<string>());
        Assert.Equal("1", record["environment"]!["CLAUDE_CODE_RESUME_INTERRUPTED_TURN"]!.GetValue<string>());
        Assert.Equal("[Go on from what is above.]", record["environment"]!["CLAUDE_CODE_RESUME_PROMPT"]!.GetValue<string>());
        // The prompt may quote the user's notes, so it is gone once the reply is.
        Assert.Empty(Directory.GetFiles(_state, "prompt-*"));
    }

    [Fact]
    public async Task The_conversation_is_a_session_file_the_program_resumes_and_nothing_is_put_on_its_input()
    {
        var request = Request("reply") with
        {
            Messages = [new ModelMessage("user", "one"), new ModelMessage("assistant", "two"), new ModelMessage("user", "three")],
        };

        await ReplyAsync(Model(), request);

        var record = Record();
        Assert.Equal(["one", "two", "three"], record["history"]!.AsArray().Select(line => line!["message"]!["content"]![0]!["text"]!.GetValue<string>()));
        Assert.Equal("", record["input"]!.GetValue<string>());
        string[] arguments = [.. record["args"]!.AsArray().Select(argument => argument!.GetValue<string>())];
        var file = arguments[Array.IndexOf(arguments, "--resume") + 1];
        Assert.Equal(_state, Path.GetDirectoryName(file));
        Assert.Equal($"{record["history"]![0]!["sessionId"]}.jsonl", Path.GetFileName(file));
        // It holds the conversation, so it is gone once the reply is.
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task Tools_are_offered_to_the_program_under_a_token_that_ends_with_the_reply()
    {
        await ReplyAsync(Model(), Request("reply") with { Tools = [Tool("read_file")] });

        var record = Record();
        string[] arguments = [.. record["args"]!.AsArray().Select(argument => argument!.GetValue<string>())];
        Assert.Contains("--mcp-config", arguments);
        Assert.Contains("--strict-mcp-config", arguments);
        var server = record["mcpConfig"]!["mcpServers"]!["enkidu"]!;
        Assert.Equal(("http", "http://127.0.0.1:1/mcp"), (server["type"]!.GetValue<string>(), server["url"]!.GetValue<string>()));
        var header = server["headers"]!["Authorization"]!.GetValue<string>();
        Assert.StartsWith("Bearer ", header);
        // Offered for the reply, and gone once it is over, with the file that held the token.
        Assert.Null(_schemas.Find(header["Bearer ".Length..]));
        Assert.Empty(Directory.GetFiles(_state, "tools-*"));
    }

    [Fact]
    public async Task The_token_is_good_while_the_program_runs()
    {
        var model = Model();
        IReadOnlyList<ToolDefinition>? seen = null;
        await foreach (var output in model.ReplyAsync(Request("linger") with { Tools = [Tool("read_file")] }, TestContext.Current.CancellationToken))
        {
            var header = Record()["mcpConfig"]!["mcpServers"]!["enkidu"]!["headers"]!["Authorization"]!.GetValue<string>();
            seen = _schemas.Find(header["Bearer ".Length..]);
            break;
        }

        Assert.Equal("read_file", Assert.Single(seen!).Name);
    }

    [Fact]
    public async Task Without_tools_no_endpoint_is_given_to_the_program_and_the_prompt_is_sent_as_it_is()
    {
        await ReplyAsync(Model(), Request("reply"));

        var record = Record();
        Assert.DoesNotContain("--mcp-config", record["args"]!.AsArray().Select(argument => argument!.GetValue<string>()));
        Assert.Null(record["mcpConfig"]);
        Assert.Empty(Directory.GetFiles(_state, "tools-*"));
    }

    [Fact]
    public async Task Calls_in_the_reply_are_handed_out_once_each_under_the_tools_own_names_and_end_it_as_tool_calls()
    {
        var outputs = await ReplyAsync(Model(), Request("toolcall") with { Tools = [Tool("read_file"), Tool("web_fetch")] });

        Assert.Equal("Let me look.", Assert.Single(outputs.OfType<ReplyText>()).Text);
        Assert.Equal(
            [new ToolCall("toolu_01", "read_file", "{\"path\":\"a.txt\"}"), new ToolCall("toolu_02", "web_fetch", "{}")],
            outputs.OfType<ReplyToolCall>().Select(call => call.Call));
        // The calls come before the end, as with every provider.
        Assert.IsType<ReplyEnd>(outputs[^1]);
        Assert.Equal("tool_calls", ((ReplyEnd)outputs[^1]).FinishReason);
        Assert.Equal(new ModelUsage(60, 5, null, 30, 6.55e-6), ((ReplyEnd)outputs[^1]).Usage);
    }

    [Theory]
    [InlineData("toolsunreachable")]
    [InlineData("toolsneedauth")]
    public async Task A_program_that_could_not_reach_the_tools_endpoint_fails_the_reply_instead_of_answering_without_tools(string script)
    {
        var failure = await Assert.ThrowsAsync<ModelException>(
            () => ReplyAsync(Model(), Request(script) with { Tools = [Tool("read_file")] }));

        Assert.Equal(TurnErrorCodes.ProviderError, failure.Code);
        Assert.Contains("tools endpoint", failure.Message);
        // Nothing of the failed offer is left behind.
        Assert.Empty(Directory.GetFiles(_state, "tools-*"));
    }

    [Fact]
    public async Task A_reply_without_tools_does_not_mind_a_program_that_reports_no_tools_server()
    {
        var outputs = await ReplyAsync(Model(), Request("toolsunreachable"));

        Assert.Equal("I have no tools.", Assert.Single(outputs.OfType<ReplyText>()).Text);
    }

    [Fact]
    public async Task Earlier_calls_and_results_are_sent_as_tool_blocks_when_there_are_tools()
    {
        var request = Request("reply") with
        {
            Messages =
            [
                new ModelMessage("user", "read it"),
                new ModelMessage("assistant", "") { ToolCalls = [new ToolCall("call:1", "read_file", "{\"path\":\"a\"}")] },
                new ModelMessage("tool", "the text") { ToolCallId = "call:1" },
            ],
            Tools = [Tool("read_file")],
        };

        await ReplyAsync(Model(), request);

        var frames = Record()["history"]!.AsArray();
        var use = frames[1]!["message"]!["content"]![0]!;
        Assert.Equal(("tool_use", "call_1", "mcp__enkidu__read_file"), (use["type"]!.GetValue<string>(), use["id"]!.GetValue<string>(), use["name"]!.GetValue<string>()));
        Assert.Equal("a", use["input"]!["path"]!.GetValue<string>());
        var result = frames[2]!["message"]!["content"]![0]!;
        Assert.Equal(("tool_result", "call_1"), (result["type"]!.GetValue<string>(), result["tool_use_id"]!.GetValue<string>()));
    }

    [Fact]
    public async Task The_system_prompt_is_followed_only_by_what_to_make_of_the_programs_own_note()
    {
        await ReplyAsync(Model(), Request("reply"));

        var prompt = Record()["prompt"]!.GetValue<string>();
        Assert.StartsWith("reply\n\n", prompt);
        // The program names its own empty folder and its own shell, which are not where the tools run.
        Assert.Contains("# Environment", prompt);
        Assert.Contains("working folder and shell", prompt);
    }

    [Fact]
    public async Task What_a_running_claude_code_leaves_in_the_environment_does_not_reach_the_program_but_the_account_settings_do()
    {
        Environment.SetEnvironmentVariable("CLAUDE_CODE_ENKIDU_TEST_SESSION", "leak");
        Environment.SetEnvironmentVariable("ANTHROPIC_ENKIDU_TEST_KEY", "kept");
        try
        {
            await ReplyAsync(Model(), Request("reply"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("CLAUDE_CODE_ENKIDU_TEST_SESSION", null);
            Environment.SetEnvironmentVariable("ANTHROPIC_ENKIDU_TEST_KEY", null);
        }

        var environment = Record()["environment"]!.AsObject();
        Assert.False(environment.ContainsKey("CLAUDE_CODE_ENKIDU_TEST_SESSION"));
        Assert.Equal("kept", environment["ANTHROPIC_ENKIDU_TEST_KEY"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_reply_cut_short_by_its_length_ends_as_length()
    {
        var outputs = await ReplyAsync(Model(), Request("maxtokens"));

        Assert.Equal("length", Assert.IsType<ReplyEnd>(outputs[^1]).FinishReason);
    }

    [Fact]
    public async Task Lines_that_are_not_frames_are_passed_over()
    {
        var outputs = await ReplyAsync(Model(), Request("noise"));

        Assert.Equal("Fine", Assert.Single(outputs.OfType<ReplyText>()).Text);
    }

    [Theory]
    [InlineData("signedout", TurnErrorCodes.ProviderAuth)]
    [InlineData("ratelimited", TurnErrorCodes.RateLimited)]
    [InlineData("rejected", TurnErrorCodes.RequestRejected)]
    [InlineData("overloaded", TurnErrorCodes.ProviderError)]
    public async Task A_failure_the_program_reports_becomes_the_matching_error_with_its_words(string script, string code)
    {
        var failure = await Assert.ThrowsAsync<ModelException>(() => ReplyAsync(Model(), Request(script)));

        Assert.Equal(code, failure.Code);
        Assert.NotNull(failure.ProviderMessage);
        // The words are the provider's, so only they may hold what the user said.
        Assert.DoesNotContain(failure.ProviderMessage, failure.Message);
    }

    [Fact]
    public async Task A_program_that_ends_without_a_reply_is_reported_with_what_it_said_on_its_error_output()
    {
        var failure = await Assert.ThrowsAsync<ModelException>(() => ReplyAsync(Model(), Request("failedquietly")));

        Assert.Equal(TurnErrorCodes.ProviderError, failure.Code);
        Assert.Contains("boom", failure.ProviderMessage);
    }

    [Fact]
    public async Task A_program_that_says_nothing_for_too_long_is_given_up()
    {
        // Long enough for a busy machine to start the program and let it write down who it is before it falls silent.
        var failure = await Assert.ThrowsAsync<ModelException>(() => ReplyAsync(Model(TimeSpan.FromSeconds(5)), Request("silent")));

        Assert.Equal(TurnErrorCodes.ProviderTimeout, failure.Code);
        await AssertStoppedAsync(Record()["pid"]!.GetValue<int>());
    }

    [Fact]
    public async Task Cancelling_ends_the_program_and_the_reply()
    {
        using var cancellation = new CancellationTokenSource();
        var model = Model();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in model.ReplyAsync(Request("linger"), cancellation.Token))
            {
                await cancellation.CancelAsync();
            }
        });

        await AssertStoppedAsync(Record()["pid"]!.GetValue<int>());
        Assert.Empty(Directory.GetFiles(_state, "*.jsonl"));
    }

    [Fact]
    public async Task A_program_that_cannot_be_started_is_reported_as_not_installed()
    {
        var model = new ClaudeCodeModel(() => Path.Combine(_state, "missing", "claude.exe"), _state, _schemas, Address);

        var failure = await Assert.ThrowsAsync<ModelException>(() => ReplyAsync(model, Request("reply")));

        Assert.Equal(TurnErrorCodes.ProviderNotInstalled, failure.Code);
    }

    [Fact]
    public void Variables_a_running_claude_code_leaves_are_taken_out_but_the_ones_that_pick_an_account_stay()
    {
        var environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["CLAUDECODE"] = "1",
            ["CLAUDE_CODE_SESSION_ID"] = "x",
            ["CLAUDE_CODE_MESSAGING_TOKEN"] = "x",
            ["CLAUDE_AGENT_SDK_VERSION"] = "x",
            ["CLAUDE_CODE_USE_BEDROCK"] = "1",
            ["CLAUDE_CODE_SKIP_VERTEX_AUTH"] = "1",
            ["CLAUDE_CODE_OAUTH_TOKEN"] = "x",
            ["CLAUDE_CODE_GIT_BASH_PATH"] = "x",
            ["CLAUDE_CONFIG_DIR"] = "x",
            ["ANTHROPIC_API_KEY"] = "x",
            ["PATH"] = "x",
        };

        ClaudeCodeModel.ScrubEnvironment(environment);

        Assert.Equal(
            ["ANTHROPIC_API_KEY", "CLAUDE_CODE_GIT_BASH_PATH", "CLAUDE_CODE_OAUTH_TOKEN", "CLAUDE_CODE_SKIP_VERTEX_AUTH", "CLAUDE_CODE_USE_BEDROCK", "CLAUDE_CONFIG_DIR", "PATH"],
            environment.Keys.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(401, TurnErrorCodes.ProviderAuth)]
    [InlineData(402, TurnErrorCodes.InsufficientCredit)]
    [InlineData(429, TurnErrorCodes.RateLimited)]
    [InlineData(408, TurnErrorCodes.ProviderError)]
    [InlineData(500, TurnErrorCodes.ProviderError)]
    [InlineData(null, TurnErrorCodes.ProviderError)]
    [InlineData(404, TurnErrorCodes.RequestRejected)]
    public void Failures_are_sorted_by_the_status_the_program_gives(int? status, string code) =>
        Assert.Equal(code, ClaudeCodeModel.Failure(status, "words").Code);

    [Fact]
    public void A_request_to_log_in_means_the_sign_in_is_gone_whatever_the_status()
    {
        Assert.Equal(TurnErrorCodes.ProviderAuth, ClaudeCodeModel.Failure(null, "Not logged in · Please run /login").Code);
        Assert.Equal(TurnErrorCodes.ProviderError, ClaudeCodeModel.Failure(null, "Not logged in").Code);
    }

    [Fact]
    public void The_providers_words_are_cut_to_a_length_that_is_safe_to_show()
    {
        var failure = ClaudeCodeModel.Failure(500, new string('x', 1000));

        Assert.Equal(303, failure.ProviderMessage!.Length);
        Assert.Equal(new string('x', 300), ClaudeCodeModel.Failure(500, new string('x', 300)).ProviderMessage);
    }

    private static Uri Address() => new("http://127.0.0.1:1/");

    private static ToolDefinition Tool(string name) => new(name, "A tool.", System.Text.Json.JsonDocument.Parse("""{"type":"object"}""").RootElement);

    private ClaudeCodeModel Model(TimeSpan? silenceLimit = null) => new(() => Stub, _state, _schemas, Address, silenceLimit);

    // The system prompt's first line names what the stand-in does.
    private static ModelRequest Request(string script, string model = "haiku") =>
        new(model, script, [new ModelMessage("user", "Hi")], []);

    private static async Task<List<ModelOutput>> ReplyAsync(ClaudeCodeModel model, ModelRequest request)
    {
        var outputs = new List<ModelOutput>();
        await foreach (var output in model.ReplyAsync(request, TestContext.Current.CancellationToken))
        {
            outputs.Add(output);
        }

        return outputs;
    }

    private JsonNode Record() => JsonNode.Parse(File.ReadAllText(Path.Combine(_state, "work", "stub-record.json")))!;

    private static async Task AssertStoppedAsync(int processId)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                if (process.HasExited)
                {
                    return;
                }
            }
            catch (ArgumentException)
            {
                return;
            }

            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        Assert.Fail($"Process {processId} is still running.");
    }
}
