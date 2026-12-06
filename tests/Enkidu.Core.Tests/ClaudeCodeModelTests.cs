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
        // Input is what was sent and what was read from or written to the cache; no price is claimed.
        Assert.Equal(new ModelUsage(60, 5, null), end.Usage);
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
        // The prompt may quote the user's notes, so it is gone once the reply is.
        Assert.Empty(Directory.GetFiles(_state, "prompt-*"));
    }

    [Fact]
    public async Task The_conversation_is_sent_as_frames_and_the_system_prompt_says_when_there_are_no_tools()
    {
        var tool = new ToolDefinition("read_file", "Reads.", System.Text.Json.JsonDocument.Parse("{}").RootElement);
        var request = Request("reply") with
        {
            Messages = [new ModelMessage("user", "one"), new ModelMessage("assistant", "two"), new ModelMessage("user", "three")],
            Tools = [tool],
        };

        await ReplyAsync(Model(), request);

        var record = Record();
        Assert.Equal(3, record["frames"]!.AsArray().Count);
        Assert.Equal("three", record["frames"]![2]!["message"]!["content"]![0]!["text"]!.GetValue<string>());
        Assert.StartsWith("reply\n\nNo tools are available", record["prompt"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_system_prompt_is_sent_as_it_is_when_there_are_no_tools()
    {
        await ReplyAsync(Model(), Request("reply"));

        Assert.Equal("reply", Record()["prompt"]!.GetValue<string>());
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
        var failure = await Assert.ThrowsAsync<ModelException>(() => ReplyAsync(Model(TimeSpan.FromSeconds(2)), Request("silent")));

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
    }

    [Fact]
    public async Task A_program_that_cannot_be_started_is_reported_as_not_installed()
    {
        var model = new ClaudeCodeModel(() => Path.Combine(_state, "missing", "claude.exe"), _state);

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

    private ClaudeCodeModel Model(TimeSpan? silenceLimit = null) => new(() => Stub, _state, silenceLimit);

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
