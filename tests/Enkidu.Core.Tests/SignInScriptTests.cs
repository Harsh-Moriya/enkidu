using System.Diagnostics;
using System.Text.Json;
using Enkidu.Core.Mcp;

namespace Enkidu.Core.Tests;

/// <summary>The code Enkidu has the browser server run to sign in, against a stand-in for its page.</summary>
public sealed class SignInScriptTests : IDisposable
{
    private const string Secret = "Trial-Secret-Q7x9";

    private readonly string _directory = Directory.CreateTempSubdirectory("enkidu-script-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static object Username => new { @ref = "e4" };

    private static object Password => new { @ref = "e6", type = "password" };

    // What the page did and what the script said, for a page of these fields.
    private async Task<JsonElement> RunAsync(
        object[] fields, object? afterEnter = null, string address = "https://example.com/login?next=1", string? usernameRef = "e4",
        string? passwordRef = "e6", string? movesTo = null, bool slow = false)
    {
        var node = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(folder => Path.Combine(folder, OperatingSystem.IsWindows() ? "node.exe" : "node"))
            .FirstOrDefault(File.Exists);
        Assert.SkipWhen(node is null, "Node.js is not installed.");
        var script = Path.Combine(_directory, "script.js");
        await File.WriteAllTextAsync(script, SignInTool.Script, TestContext.Current.CancellationToken);
        var scenario = new
        {
            address,
            fields,
            afterEnter,
            movesTo,
            slow,
            values = new { origin = "https://example.com", username = "alice", password = Secret, usernameRef, passwordRef },
        };
        var info = new ProcessStartInfo(node!, [Path.Combine(AppContext.BaseDirectory, "SignInHarness.js"), script])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(info)!;
        await process.StandardInput.WriteAsync(JsonSerializer.Serialize(scenario));
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var errors = await process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.True(process.ExitCode == 0, errors);
        return JsonElement.Parse(await output);
    }

    private static string Text(JsonElement seen, string name) => seen.GetProperty(name).GetRawText();

    private static void Refused(JsonElement seen, string why)
    {
        Assert.Equal(why, seen.GetProperty("result").GetProperty("refused").GetString());
        Assert.Equal("[]", Text(seen, "typed"));
        Assert.Equal("[]", Text(seen, "pressed"));
    }

    [Fact]
    public async Task The_sign_in_is_typed_and_entered_and_only_the_address_without_its_query_comes_back()
    {
        var seen = await RunAsync([Username, Password], new { address = "https://example.com/home?session=abc#top" });

        Assert.Equal($"""[["e4","alice"],["e6","{Secret}"]]""", Text(seen, "typed"));
        Assert.Equal("""[["e6","Enter"]]""", Text(seen, "pressed"));
        Assert.Equal("""{"address":"https://example.com/home","cleared":false}""", Text(seen, "result"));
    }

    [Theory]
    [InlineData("http://example.com/login")]
    [InlineData("https://example.com:8443/login")]
    [InlineData("https://login.example.com/login")]
    [InlineData("https://example.com.evil.test/login")]
    [InlineData("about:blank")]
    public async Task Nothing_is_typed_on_a_page_of_another_scheme_host_or_port(string address)
    {
        var seen = await RunAsync([Username, Password], address: address);

        Refused(seen, "address");
    }

    [Fact]
    public async Task A_page_that_moves_while_it_is_looked_at_is_given_nothing()
    {
        var seen = await RunAsync([Username, Password], movesTo: "https://evil.test/login");

        Refused(seen, "address");
        Assert.Equal("https://evil.test", seen.GetProperty("result").GetProperty("at").GetString());
    }

    [Theory]
    [InlineData("other", "password", "INPUT", "frame")]
    [InlineData("main", "text", "INPUT", "type")]
    [InlineData("main", "search", "INPUT", "type")]
    [InlineData("main", "password", "DIV", "type")]
    public async Task The_password_is_typed_only_into_a_password_input_of_the_page_itself(string frame, string type, string tag, string why)
    {
        var seen = await RunAsync([Username, new { @ref = "e6", frame, type, tag }]);

        Refused(seen, why);
    }

    [Fact]
    public async Task A_username_field_in_a_frame_or_a_ref_that_is_not_there_is_given_nothing()
    {
        Refused(await RunAsync([new { @ref = "e4", frame = "other" }, Password]), "frame");
        Refused(await RunAsync([Username, Password], passwordRef: "e9"), "ref");
    }

    [Fact]
    public async Task One_field_alone_is_typed_and_entered_for_a_sign_in_over_two_pages()
    {
        var first = await RunAsync([Username], passwordRef: null);
        var second = await RunAsync([Password], usernameRef: null);

        Assert.Equal(("""[["e4","alice"]]""", """[["e4","Enter"]]"""), (Text(first, "typed"), Text(first, "pressed")));
        Assert.Equal(($"""[["e6","{Secret}"]]""", """[["e6","Enter"]]"""), (Text(second, "typed"), Text(second, "pressed")));
    }

    [Theory]
    // Left as it was, hidden, turned into a field that shows it, and on a page too slow to finish loading.
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public async Task A_field_still_filled_afterwards_is_emptied(bool hides, bool shows, bool slow)
    {
        var seen = await RunAsync([Username, Password], new { keeps = true, hides, shows }, slow: slow);

        Assert.Equal("""["e4"]""", Text(seen, "left"));
        Assert.True(seen.GetProperty("result").GetProperty("cleared").GetBoolean());
    }

    [Fact]
    public async Task A_field_that_cannot_be_emptied_or_that_goes_wrong_once_typed_into_is_reported_as_unsure()
    {
        var stuck = await RunAsync([Username, new { @ref = "e6", type = "password", stuck = true }], new { keeps = true });
        // The error repeats what was typed, as the server's does.
        var refusing = await RunAsync([Username, new { @ref = "e6", type = "password", refuses = true }]);

        Assert.Equal("""{"unsure":true}""", Text(stuck, "result"));
        Assert.Equal("""{"unsure":true}""", Text(refusing, "result"));
    }

    [Fact]
    public async Task A_username_field_that_will_not_take_text_stops_before_the_password()
    {
        var seen = await RunAsync([new { @ref = "e4", refuses = true }, Password]);

        Refused(seen, "field");
    }

    [Fact]
    public async Task A_page_that_has_left_has_nothing_to_empty()
    {
        var seen = await RunAsync([Username, Password], new { keeps = true, leaves = true, address = "https://example.com/home" });

        Assert.Equal("""{"address":"https://example.com/home","cleared":false}""", Text(seen, "result"));
        // The page may put it back, so it is emptied all the same.
        Assert.DoesNotContain("e6", Text(seen, "held"));
    }
}
