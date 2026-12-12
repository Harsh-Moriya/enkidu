using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class ToolTests : IDisposable
{
    private readonly TemporaryHome _home = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("enkidu-work-").FullName;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>What each call that was examined said it would do.</summary>
    private readonly List<ToolIntent> _asked = [];

    private ToolRegistry Registry => new(
        [ReadFileTool.Create(Sandbox.ForTests(new SandboxSettings(), [], []), _home.Paths.ToolOutputDirectory, _home.Paths.ConfigDirectory)],
        new Secrets(_home.Paths, _ => null),
        _home.Paths.ToolOutputDirectory);

    public void Dispose()
    {
        _home.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Theory]
    [InlineData("""{"path":"notes.txt"}""", "one\ntwo\nthree\n")]
    [InlineData("""{"path":"notes.txt","offset":2}""", "(Lines 2 to 3 of 3.)\ntwo\nthree")]
    [InlineData("""{"path":"notes.txt","limit":1}""", "(Lines 1 to 1 of 3.)\none")]
    [InlineData("""{"path":"notes.txt","offset":3,"limit":2147483647}""", "(Lines 3 to 3 of 3.)\nthree")]
    [InlineData("""{"path":"notes.txt","offset":null,"limit":null}""", "one\ntwo\nthree\n")]
    [InlineData("""{"path":"empty.txt"}""", "(The file is empty.)")]
    public async Task A_file_in_the_working_folder_is_read_whole_or_by_lines(string arguments, string expected)
    {
        Write("notes.txt", "one\ntwo\nthree\n");
        Write("empty.txt", "");

        Assert.Equal(new ToolResult(expected, Failed: false), await ReadAsync(arguments));
    }

    [Fact]
    public async Task A_full_path_needs_no_working_folder_and_the_encoding_follows_the_file()
    {
        var file = Path.Combine(_folder, "wide.txt");
        File.WriteAllText(file, "héllo", Encoding.Unicode);

        var result = await RunAsync(Call(JsonSerializer.Serialize(new { path = file })), folder: null);

        Assert.Equal(new ToolResult("héllo", Failed: false), result);
    }

    [Theory]
    [InlineData("{", "not valid JSON")]
    [InlineData("[]", "must be a JSON object")]
    [InlineData("", "path is required")]
    [InlineData("""{"path":3}""", "path is required")]
    [InlineData("""{"path":"gone.txt"}""", "There is no file")]
    [InlineData("""{"path":"."}""", "is a folder")]
    [InlineData("""{"path":"data.bin"}""", "is not a text file")]
    [InlineData("""{"path":"notes.txt","offset":0}""", "offset must be a whole number")]
    [InlineData("""{"path":"notes.txt","limit":"2"}""", "limit must be a whole number")]
    [InlineData("""{"path":"notes.txt","offset":2}""", "has 1 lines")]
    public async Task What_cannot_be_read_is_explained_to_the_model(string arguments, string reason)
    {
        Write("notes.txt", "one");
        Write("data.bin", "a\0b");

        var result = await ReadAsync(arguments);

        Assert.True(result.Failed);
        Assert.Contains(reason, result.Output);
    }

    [Fact]
    public async Task A_call_the_model_cannot_make_here_is_refused()
    {
        var unknown = await RunAsync(new ToolCall("1", "delete_everything", "{}"), _folder);
        var relative = await RunAsync(Call("""{"path":"notes.txt"}"""), folder: null);
        await ReadAsync("""{"path":"../far.txt","offset":0}""");
        await ReadAsync("""{"path":"../far.txt","limit":"2"}""");

        Assert.Equal(new ToolResult("There is no tool named delete_everything.", Failed: true), unknown);
        Assert.True(relative.Failed);
        Assert.Contains("no working folder", relative.Output);
        // None of these is worth troubling the user about.
        Assert.Empty(_asked);
    }

    [Theory]
    [InlineData("notes.txt", false)]
    [InlineData("missing/deeper/notes.txt", false)]
    [InlineData("sub/../notes.txt", false)]
    [InlineData("..", true)]
    [InlineData("../notes.txt", true)]
    [InlineData("sub/../../notes.txt", true)]
    public async Task Reading_outside_the_working_folder_is_asked_about_and_inside_it_is_not(string path, bool outside)
    {
        await ReadAsync(JsonSerializer.Serialize(new { path }));

        var intent = Assert.Single(_asked);
        Assert.Equal(outside, intent.MustAsk);
        Assert.StartsWith($"Read {Path.GetFullPath(path, _folder)}", intent.Summary);
        Assert.Equal(outside, intent.Summary.EndsWith(", outside the working folder"));
    }

    [Fact]
    public async Task Only_the_folder_itself_and_the_kept_outputs_are_read_without_asking()
    {
        var sibling = _folder + "-notes.txt";
        var kept = Path.Combine(_home.Paths.ToolOutputDirectory, "kept.txt");
        var secrets = _home.Paths.SecretsFile;

        foreach (var (path, folder) in new[] { (sibling, _folder), (secrets, _folder), (kept, _folder), (kept, null), (sibling, (string?)null) })
        {
            await RunAsync(Call(JsonSerializer.Serialize(new { path })), folder);
        }

        Assert.Equal([true, true, false, false, true], _asked.Select(intent => intent.MustAsk));
        // With no folder to be outside of, none is spoken of.
        Assert.Equal($"Read {sibling}", _asked[^1].Summary);
    }

    [Fact]
    public async Task A_link_in_the_working_folder_is_judged_by_where_it_leads()
    {
        var elsewhere = Directory.CreateTempSubdirectory("enkidu-elsewhere-").FullName;
        var links = new[] { "out", "in", "twice", "round", "about" }.Select(name => Path.Combine(_folder, name)).ToArray();
        try
        {
            File.WriteAllText(Path.Combine(elsewhere, "key.txt"), "private");
            Directory.CreateDirectory(Path.Combine(_folder, "real"));
            Write(Path.Combine("real", "notes.txt"), "shared");
            LinkFolder(links[0], elsewhere);
            LinkFolder(links[1], Path.Combine(_folder, "real"));
            LinkFolder(links[2], links[1]);
            LinkFolder(links[3], links[4]);
            LinkFolder(links[4], links[3]);

            var outside = await ReadAsync("""{"path":"out/key.txt"}""");
            var inside = await ReadAsync("""{"path":"twice/notes.txt"}""");
            var loop = await ReadAsync("""{"path":"round/notes.txt"}""");

            Assert.Equal(["private", "shared"], [outside.Output, inside.Output]);
            Assert.True(_asked[0].MustAsk);
            Assert.Equal(
                $"Read {Path.Combine(_folder, "out", "key.txt")}, which leads to {Path.Combine(elsewhere, "key.txt")}, outside the working folder",
                _asked[0].Summary);
            Assert.False(_asked[1].MustAsk);
            Assert.Contains("too many links", loop.Output);
            Assert.Equal(2, _asked.Count);
        }
        finally
        {
            // Taken down one by one, as a loop of links defeats deleting the folder that holds them.
            // On Linux a link is a file, and one whose target was taken down first cannot be deleted as a folder.
            foreach (var link in links.Where(link => new DirectoryInfo(link).LinkTarget is not null))
            {
                if (OperatingSystem.IsWindows())
                {
                    Directory.Delete(link);
                }
                else
                {
                    File.Delete(link);
                }
            }

            Directory.Delete(elsewhere, recursive: true);
        }
    }

    [Fact]
    public async Task The_secrets_are_asked_about_even_when_the_working_folder_holds_them()
    {
        var root = Directory.GetParent(_home.Paths.ConfigDirectory)!.FullName;
        Directory.CreateDirectory(_home.Paths.ConfigDirectory);
        File.WriteAllText(_home.Paths.SecretsFile, "FLAG=on\n");
        File.WriteAllText(Path.Combine(root, "plain.txt"), "plain");

        await RunAsync(Call("""{"path":"config/secrets.env"}"""), root);
        await RunAsync(Call("""{"path":"plain.txt"}"""), root);

        Assert.Equal(
            [
                (true, true, $"Read {_home.Paths.SecretsFile}, in the folder that holds Enkidu's secrets, which is always asked about"),
                (false, false, $"Read {Path.Combine(root, "plain.txt")}"),
            ],
            _asked.Select(intent => (intent.MustAsk, intent.AskEvenIfGranted, intent.Summary)));
    }

    [Fact]
    public async Task A_refused_call_is_not_run_and_nothing_outside_is_looked_at_before_it_is_allowed()
    {
        var result = await Registry.RunAsync(
            Call("""{"path":"../no-such-file.txt"}"""),
            new ToolContext(_folder),
            Guid.NewGuid(),
            (_, _) => Task.FromResult<string?>("Not this one."),
            Cancellation);

        // Had it looked, it would have said there is no such file.
        Assert.Equal(new ToolResult("Not this one.", Failed: true), result);
    }

    [Fact]
    public async Task A_yes_that_arrives_as_the_call_is_cancelled_runs_nothing()
    {
        using var cancel = new CancellationTokenSource();
        var ran = false;
        var tool = new Tool(
            new ToolDefinition("act", "Acts.", JsonElement.Parse("""{"type":"object"}""")),
            (_, _) => new ToolIntent("Act"),
            (_, _, _) =>
            {
                ran = true;
                return Task.FromResult<ToolOutput>("done");
            });
        var registry = new ToolRegistry([tool], new Secrets(_home.Paths, _ => null), _home.Paths.ToolOutputDirectory);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => registry.RunAsync(
            new ToolCall("1", "act", "{}"),
            new ToolContext(_folder),
            Guid.NewGuid(),
            async (_, _) =>
            {
                await cancel.CancelAsync();
                return null;
            },
            cancel.Token));

        Assert.False(ran);
    }

    [Fact]
    public async Task A_file_too_large_to_hold_is_not_read()
    {
        using (var file = File.Create(Path.Combine(_folder, "huge.log")))
        {
            file.SetLength((10 * 1024 * 1024) + 1);
        }

        var result = await ReadAsync("""{"path":"huge.log"}""");

        Assert.True(result.Failed);
        Assert.Contains("larger than 10 MB", result.Output);
    }

    [Fact]
    public async Task Secrets_never_reach_the_model_however_they_are_read()
    {
        Directory.CreateDirectory(_home.Paths.ConfigDirectory);
        File.WriteAllText(
            _home.Paths.SecretsFile, "# OLD_KEY=old-key-1234\nOPENROUTER_API_KEY=\"sk-or-5678abcd\"\nFLAG=on\n");
        var file = JsonSerializer.Serialize(new { path = _home.Paths.SecretsFile });
        Write("copied.txt", "the key is sk-or-5678abcd, turned on");

        var direct = await ReadAsync(file);
        var copied = await ReadAsync("""{"path":"copied.txt"}""");

        Assert.Equal("# OLD_KEY=[secret removed]\nOPENROUTER_API_KEY=\"[secret removed]\"\nFLAG=on\n", direct.Output);
        Assert.Equal("the key is [secret removed], turned on", copied.Output);
    }

    [Fact]
    public async Task A_long_output_keeps_its_start_and_end_and_the_rest_can_be_read_from_the_file_named()
    {
        var lines = Enumerable.Range(1, 5000).Select(n => $"line {n:0000} of the long file");
        var content = string.Join('\n', lines);
        Write("long.txt", content);
        var id = Guid.NewGuid();

        var result = await Registry.RunAsync(
            Call("""{"path":"long.txt"}"""), new ToolContext(_folder), id, Allow, Cancellation);

        var spill = Path.Combine(_home.Paths.ToolOutputDirectory, $"{id}.txt");
        Assert.Equal(content, File.ReadAllText(spill));
        Assert.True(result.Output.Length < 30_000);
        Assert.StartsWith("line 0001 of the long file\n", result.Output);
        Assert.EndsWith("\nline 5000 of the long file", result.Output);
        Assert.Contains($"5000 lines, is in {spill}.", result.Output);
        var parts = result.Output.Split('\n');
        var at = Array.FindIndex(parts, line => line.StartsWith('['));
        var kept = string.Join('\n', parts[..at]).Length + 1 + string.Join('\n', parts[(at + 1)..]).Length;
        Assert.StartsWith($"[{content.Length - kept} characters are left out here,", parts[at]);
        // Cut between lines, and the line named is the first one left out.
        var note = result.Output.Split('\n').Single(line => line.StartsWith('['));
        var named = int.Parse(note.Split("from line ")[1].Split(' ')[0]);
        Assert.Contains($"line {named - 1:0000} of the long file\n[", result.Output);

        var missed = await ReadAsync(JsonSerializer.Serialize(new { path = spill, offset = named, limit = 1 }));
        Assert.EndsWith($"\nline {named:0000} of the long file", missed.Output);
    }

    [Fact]
    public async Task One_long_line_is_cut_without_splitting_a_character()
    {
        // Each pair is one character, placed so that both cuts would fall inside one.
        Write("wide.txt", "a" + string.Concat(Enumerable.Repeat("\U0001F600", 20_000)) + "b");

        var result = await ReadAsync("""{"path":"wide.txt"}""");

        var kept = result.Output.Split('\n');
        Assert.Equal(19_999, kept[0].Length);
        Assert.Equal(5_999, kept[^1].Length);
        Assert.Equal(result.Output, Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(result.Output)));
    }

    [Fact]
    public async Task A_cut_is_not_moved_to_a_line_end_far_from_it()
    {
        Write("uneven.txt", "title\n" + new string('x', 50_000) + "\nend");

        var result = await ReadAsync("""{"path":"uneven.txt"}""");

        var kept = result.Output.Split('\n');
        Assert.Equal(["title", new string('x', 20_000 - 6)], kept[..2]);
        Assert.Equal([new string('x', 6_000 - 4), "end"], kept[^2..]);
    }

    private Task<ToolResult> ReadAsync(string arguments) => RunAsync(Call(arguments), _folder);

    private Task<ToolResult> RunAsync(ToolCall call, string? folder) =>
        Registry.RunAsync(call, new ToolContext(folder), Guid.NewGuid(), Allow, Cancellation);

    private Task<string?> Allow(ToolIntent intent, CancellationToken cancellationToken)
    {
        _asked.Add(intent);
        return Task.FromResult<string?>(null);
    }

    // A junction needs no special right on Windows, unlike a symbolic link.
    private static void LinkFolder(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }

        using var made = Process.Start(
            new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target]) { CreateNoWindow = true, RedirectStandardOutput = true })!;
        made.WaitForExit();
        Assert.Equal(0, made.ExitCode);
    }

    private static ToolCall Call(string arguments) => new("call-1", "read_file", arguments);

    private void Write(string name, string content) => File.WriteAllText(Path.Combine(_folder, name), content);
}
