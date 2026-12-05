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

    private ToolRegistry Registry => new(
        [ReadFileTool.Create()], new Secrets(_home.Paths, _ => null), _home.Paths.ToolOutputDirectory);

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

        var result = await Registry.RunAsync(
            Call(JsonSerializer.Serialize(new { path = file })), new ToolContext(null), Guid.NewGuid(), Cancellation);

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
        var unknown = await Registry.RunAsync(
            new ToolCall("1", "delete_everything", "{}"), new ToolContext(_folder), Guid.NewGuid(), Cancellation);
        var relative = await Registry.RunAsync(
            Call("""{"path":"notes.txt"}"""), new ToolContext(null), Guid.NewGuid(), Cancellation);

        Assert.Equal(new ToolResult("There is no tool named delete_everything.", Failed: true), unknown);
        Assert.True(relative.Failed);
        Assert.Contains("no working folder", relative.Output);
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

        var result = await Registry.RunAsync(Call("""{"path":"long.txt"}"""), new ToolContext(_folder), id, Cancellation);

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

    private Task<ToolResult> ReadAsync(string arguments) =>
        Registry.RunAsync(Call(arguments), new ToolContext(_folder), Guid.NewGuid(), Cancellation);

    private static ToolCall Call(string arguments) => new("call-1", "read_file", arguments);

    private void Write(string name, string content) => File.WriteAllText(Path.Combine(_folder, name), content);
}
