using System.Text.Json;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

/// <summary>What <c>send_file</c> lets out of the computer.</summary>
public sealed class SendFileToolTests : IDisposable
{
    private readonly TemporaryHome _home = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("enkidu-send-").FullName;
    private readonly string _elsewhere = Directory.CreateTempSubdirectory("enkidu-else-").FullName;
    private readonly List<ToolIntent> _asked = [];
    private readonly List<(string Path, string? Caption)> _sent = [];

    public void Dispose()
    {
        _home.Dispose();
        Directory.Delete(_folder, recursive: true);
        Directory.Delete(_elsewhere, recursive: true);
    }

    [Fact]
    public async Task A_file_in_the_working_folder_or_a_files_folder_is_sent_without_being_asked_about()
    {
        var here = Write(Path.Combine(_folder, "report.txt"));
        var kept = Write(Path.Combine(_home.Paths.FilesDirectoryOf("hunt"), "cv.pdf"));

        var first = await SendAsync(new { path = "report.txt", caption = "Today's" });
        var second = await SendAsync(new { path = kept }, SandboxMode.Required);

        Assert.Equal(new ToolResult("Sent report.txt to the user's phone.", Failed: false), first);
        Assert.False(second.Failed, second.Output);
        Assert.Equal([(here, "Today's"), (kept, null)], _sent);
        Assert.All(_asked, intent => Assert.False(intent.MustAsk));
    }

    [Fact]
    public async Task A_file_elsewhere_is_asked_about_even_when_the_tool_is_allowed()
    {
        var other = Write(Path.Combine(_elsewhere, "notes.txt"));

        var result = await SendAsync(new { path = other });

        Assert.False(result.Failed, result.Output);
        Assert.True(Assert.Single(_asked).MustAsk);
        Assert.Contains("outside the working folder", _asked[0].Summary);
    }

    [Fact]
    public async Task A_confined_chat_cannot_send_a_file_from_elsewhere()
    {
        var other = Write(Path.Combine(_elsewhere, "notes.txt"));

        var result = await SendAsync(new { path = other }, SandboxMode.Required);

        Assert.True(result.Failed, result.Output);
        Assert.Empty(_sent);
    }

    // What a server saved by name is the user's to have, though the folder is outside the files folders.
    [Theory]
    [InlineData("mcp/browser/shot.png")]
    [InlineData("spaces/work/mcp/browser/shot.png")]
    public async Task A_file_a_server_saved_is_sent_after_a_yes(string saved)
    {
        var target = Write(Path.Combine(_home.Paths.Home, saved));

        var result = await SendAsync(new { path = target });

        Assert.False(result.Failed, result.Output);
        Assert.True(Assert.Single(_asked).MustAsk);
        Assert.Single(_sent);
    }

    [Theory]
    [InlineData("secrets.env")]
    [InlineData("policy")]
    [InlineData("database")]
    [InlineData("mcp.yaml")]
    [InlineData("beside the servers' folders")]
    public async Task Enkidus_own_folders_are_never_sent(string what)
    {
        var target = Write(what switch
        {
            "secrets.env" => _home.Paths.SecretsFile,
            "policy" => _home.Paths.PolicyFile,
            "mcp.yaml" => _home.Paths.McpFile,
            "beside the servers' folders" => Path.Combine(_home.Paths.Home, "mcp", "notes.txt"),
            _ => Path.Combine(_home.Paths.Home, "state", "enkidu.db"),
        });

        var result = await SendAsync(new { path = target });

        Assert.Equal(new ToolResult($"{target} is in Enkidu's own folders, which are never sent.", Failed: true), result);
        Assert.Empty(_sent);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task A_link_that_leads_to_the_secrets_is_not_sent_wherever_it_is()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs more rights on Windows.");
        var secrets = Write(_home.Paths.SecretsFile);
        Directory.CreateDirectory(_home.Paths.FilesDirectory);
        string[] links = [Path.Combine(_folder, "a"), Path.Combine(_home.Paths.FilesDirectory, "b"), Path.Combine(_elsewhere, "c")];
        foreach (var link in links)
        {
            File.CreateSymbolicLink(link, secrets);

            var result = await SendAsync(new { path = link });

            Assert.True(result.Failed, $"{link}: {result.Output}");
        }

        Assert.Empty(_sent);
    }

    [Fact]
    public async Task A_file_that_cannot_be_sent_says_why()
    {
        var empty = Path.Combine(_folder, "empty.txt");
        File.WriteAllBytes(empty, []);
        var big = Path.Combine(_folder, "big.bin");
        using (var file = File.Create(big))
        {
            file.SetLength(50 * 1024 * 1024 + 1);
        }

        Assert.Equal($"There is no file {Path.Combine(_folder, "missing.txt")}.", (await SendAsync(new { path = "missing.txt" })).Output);
        Assert.Equal($"{_folder} is a folder, not a file.", (await SendAsync(new { path = _folder })).Output);
        Assert.Equal($"{empty} is empty, so there is nothing to send.", (await SendAsync(new { path = "empty.txt" })).Output);
        Assert.Equal($"{big} is larger than 50 MB, too large to send.", (await SendAsync(new { path = "big.bin" })).Output);
        Assert.StartsWith("caption", (await SendAsync(new { path = "big.bin", caption = new string('x', 1025) })).Output);
        Assert.Empty(_sent);
    }

    private static string Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "content");
        return FileReach.Real(path);
    }

    private Task<ToolResult> SendAsync(object arguments, SandboxMode? mode = null)
    {
        var sandbox = Sandbox.ForTests(new SandboxSettings(), [_home.Paths.Home, _home.Paths.ConfigDirectory], []);
        var tool = SendFileTool.Create(sandbox, _home.Paths, (path, caption, _, _) =>
        {
            _sent.Add((path, caption));
            return Task.FromResult($"Sent {Path.GetFileName(path)} to the user's phone.");
        });
        var registry = new ToolRegistry([tool], new Secrets(_home.Paths, _ => null), _home.Paths.ToolOutputDirectory);
        return registry.RunAsync(
            new ToolCall("1", "send_file", JsonSerializer.Serialize(arguments)),
            new ToolContext(_folder, Sandbox: mode is { } set ? new SandboxRule(set, Network: false) : null),
            Guid.NewGuid(),
            (intent, _) =>
            {
                _asked.Add(intent);
                return Task.FromResult<string?>(null);
            },
            TestContext.Current.CancellationToken);
    }
}
