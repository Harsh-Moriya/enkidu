using System.Text.Json;
using Enkidu.Core.Mcp;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class SignInToolTests : IAsyncLifetime
{
    private const string Secret = "Trial-Secret-Q7x9";

    private const string Both = """{"entry":"site","username_ref":"e4","password_ref":"e6"}""";

    private static readonly Guid Chat = Guid.Parse("01900000-0000-7000-8000-000000000001");

    private readonly TemporaryHome _home = new();
    private readonly Vault _vault;
    private readonly McpServers _servers;

    public SignInToolTests()
    {
        _vault = new Vault(_home.Paths);
        _servers = new McpServers(new Secrets(_home.Paths, _ => null), Sandbox.ForTests(new SandboxSettings(), [], []));
        _vault.Set("site", "https://example.com", "alice", Secret);
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static ToolContext Context => new(null, ConversationId: Chat);

    // Where the stand-in browser keeps the code it was sent and reads what to answer.
    private string Output => Directory.CreateDirectory(Path.Combine(_home.Paths.Home, "out")).FullName;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _servers.DisposeAsync();
        _home.Dispose();
    }

    private McpServerDefinition Browser(string more = "--browser-tools", bool signIn = true)
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(
            _home.Paths.McpFile,
            $"servers:\n  browser:\n    command: '{StubMcp.Program}'\n    args: [--isolated, --output-dir, '{Output}', {more}]\n"
            + (signIn ? "    sign_in: true\n" : ""));
        return McpConfig.Scan(_home.Paths, null).Servers.Single();
    }

    // The tool over a browser that is running for the chat, which answers as given.
    private async Task<(Tool Tool, McpServerDefinition Server)> OpenAsync(string? reply = null, string more = "--browser-tools")
    {
        var server = Browser(more);
        if (reply is not null)
        {
            File.WriteAllText(Path.Combine(Output, "reply.txt"), reply);
        }

        await _servers.StartAsync(server, null, Cancellation, Chat);
        return (SignInTool.Create(_vault, [server], _servers)!, server);
    }

    private static Task<ToolOutput> RunAsync(Tool tool, string arguments = Both, CancellationToken? cancellationToken = null) =>
        tool.RunAsync(JsonElement.Parse(arguments), Context, cancellationToken ?? Cancellation);

    private string Code() => File.ReadAllText(Path.Combine(Output, "code.js"));

    private static string Seen(string result) => $"### Result\n{result}\n### Ran Playwright code\n```js\n{{code}}\n```";

    [Fact]
    public void It_is_there_only_with_a_stored_sign_in_and_a_browser_for_signing_in()
    {
        var browser = Browser();
        var tool = SignInTool.Create(_vault, [browser], _servers)!;

        Assert.Equal("sign_in", tool.Definition.Name);
        Assert.Contains("site (https://example.com)", tool.Definition.Description);
        Assert.Contains("\"enum\": [\"site\"]", tool.Definition.Parameters.GetRawText());
        Assert.DoesNotContain(Secret, tool.Definition.Description + tool.Definition.Parameters.GetRawText());
        Assert.Null(SignInTool.Create(_vault, [Browser(signIn: false)], _servers));
        _vault.Remove("site");
        Assert.Null(SignInTool.Create(_vault, [browser], _servers));
    }

    [Fact]
    public void The_user_is_asked_with_the_site_the_username_and_the_entry()
    {
        var intent = SignInTool.Create(_vault, [Browser()], _servers)!.Examine(JsonElement.Parse(Both), Context);

        Assert.Equal("Sign in to https://example.com as alice with the stored sign-in site, in the browser of the MCP server browser", intent.Summary);
        Assert.False(intent.MustAsk);
    }

    [Theory]
    [InlineData("""{"entry":"other","password_ref":"e6"}""", "There is no stored sign-in named other")]
    [InlineData("""{"entry":"site"}""", "username_ref, password_ref or both")]
    [InlineData("""{"entry":"site","password_ref":"input[type=password]"}""", "a ref from browser_snapshot")]
    [InlineData("""{"entry":"site","password_ref":"e6, input"}""", "a ref from browser_snapshot")]
    [InlineData("""{"entry":"site","username_ref":"f2"}""", "a ref from browser_snapshot")]
    public void A_call_that_makes_no_sense_is_refused_before_anything_is_asked(string arguments, string reason)
    {
        var tool = SignInTool.Create(_vault, [Browser()], _servers)!;

        var refused = Assert.Throws<ToolException>(() => tool.Examine(JsonElement.Parse(arguments), Context));

        Assert.Contains(reason, refused.Message);
    }

    [Fact]
    public async Task The_model_is_told_fixed_words_and_the_new_address_and_nothing_of_the_reply_that_repeats_the_password()
    {
        var (tool, _) = await OpenAsync();
        File.WriteAllText(Path.Combine(Output, "console-1.log"), $"typed {Secret}");

        var output = await RunAsync(tool);

        Assert.Equal(
            "Typed the stored sign-in site and pressed Enter. The page is at https://example.com/home. Take a browser_snapshot to see whether it worked.",
            output.Text);
        var code = Code();
        Assert.StartsWith("async page => await (", code);
        Assert.EndsWith(
            $$""")(page, {"origin":"https://example.com","username":"alice","password":"{{Secret}}","usernameRef":"e4","passwordRef":"e6"})""", code);
        // What the browser logged is blanked straight away, not only when it ends.
        Assert.Equal("typed [secret removed]", File.ReadAllText(Path.Combine(Output, "console-1.log")));
    }

    [Fact]
    public async Task The_password_is_not_sent_for_a_page_that_asks_only_for_the_username()
    {
        var (tool, _) = await OpenAsync();

        var output = await RunAsync(tool, """{"entry":"site","username_ref":"f2e4"}""");

        Assert.DoesNotContain(Secret, Code());
        Assert.StartsWith("Typed the username of the stored sign-in site and pressed Enter.", output.Text);
    }

    [Fact]
    public async Task A_field_that_had_to_be_emptied_is_said_to_have_been()
    {
        var (tool, _) = await OpenAsync(Seen("""{"address":"https://example.com/login","cleared":true}"""));

        var output = await RunAsync(tool);

        Assert.Contains("still filled afterwards and has been emptied", output.Text);
        Assert.DoesNotContain(Secret, output.Text);
    }

    [Theory]
    [InlineData("""{"refused":"address","at":"https://evil.test"}""", "the page open in the browser is at https://evil.test, and the sign-in site is only for https://example.com")]
    [InlineData("""{"refused":"frame","at":"https://example.com"}""", "inside an embedded frame")]
    [InlineData("""{"refused":"type","at":"https://example.com"}""", "e6 is not a password field")]
    [InlineData("""{"refused":"ref","at":"https://example.com"}""", "Take a new browser_snapshot")]
    [InlineData("""{"refused":"field","at":"https://example.com"}""", "e4 would not take the username")]
    public async Task A_refusal_says_why_and_leaves_the_browser_as_it_was(string result, string reason)
    {
        var (tool, server) = await OpenAsync(Seen(result));

        var refused = await Assert.ThrowsAsync<ToolException>(() => RunAsync(tool));

        Assert.Contains(reason, refused.Message);
        Assert.StartsWith("Nothing", refused.Message);
        Assert.DoesNotContain(Secret, refused.Message);
        Assert.True(_servers.IsRunning(server, null, Chat));
    }

    [Theory]
    [InlineData("error:### Error\nlocator.fill: Timeout\n{code}")]
    [InlineData("### Result\n{\"unsure\":true}\n### Ran Playwright code\n{code}")]
    [InlineData("### Modal state\n- a dialog\n{code}")]
    [InlineData("### Result\nnot what was asked for {code}")]
    [InlineData("### Result\n{}\n### Ran Playwright code\n{code}")]
    [InlineData("crash")]
    public async Task A_browser_whose_page_cannot_be_vouched_for_is_closed(string reply)
    {
        var (tool, server) = await OpenAsync(reply);

        var failed = await Assert.ThrowsAsync<ToolException>(() => RunAsync(tool));

        Assert.Contains("could not be checked, so the browser has been closed", failed.Message);
        Assert.DoesNotContain(Secret, failed.Message);
        Assert.False(_servers.IsRunning(server, null, Chat));
    }

    [Fact]
    public async Task A_sign_in_that_is_stopped_halfway_closes_the_browser()
    {
        var (tool, server) = await OpenAsync("hang");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        var signing = RunAsync(tool, cancellationToken: stop.Token);
        while (!File.Exists(Path.Combine(Output, "code.js")))
        {
            await Task.Delay(20, Cancellation);
        }

        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => signing);
        Assert.False(_servers.IsRunning(server, null, Chat));
    }

    [Fact]
    public async Task Nothing_is_sent_to_a_browser_that_is_not_running_or_cannot_do_it()
    {
        var without = await OpenAsync(more: "--headless");

        var cannot = await Assert.ThrowsAsync<ToolException>(() => RunAsync(without.Tool));
        await _servers.DisposeAsync();
        var gone = await Assert.ThrowsAsync<ToolException>(() => RunAsync(without.Tool));

        Assert.Contains("has no browser_run_code_unsafe tool", cannot.Message);
        Assert.Contains("is not running. Call use_server with browser", gone.Message);
        Assert.False(File.Exists(Path.Combine(Output, "code.js")));
    }
}
