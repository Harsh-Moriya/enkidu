using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class FileToolTests : IDisposable
{
    private readonly TemporaryHome _home = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("enkidu-work-").FullName;

    /// <summary>What each call that was examined said it would do.</summary>
    private readonly List<ToolIntent> _asked = [];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private ToolRegistry Registry => new(
        [WriteFileTool.Create(Sandbox.ForTests(new SandboxSettings(), [], []), _home.Paths), EditFileTool.Create(Sandbox.ForTests(new SandboxSettings(), [], []), _home.Paths)],
        new Secrets(_home.Paths, _ => null),
        _home.Paths.ToolOutputDirectory);

    public void Dispose()
    {
        _home.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task A_change_in_Enkidus_folders_is_always_asked_about_by_where_a_link_to_them_really_leads()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs more rights on Windows.");
        var real = Directory.CreateDirectory(Path.Combine(Sandbox.Real(_folder), "dotfiles", "enkidu")).FullName;
        var link = Path.Combine(_folder, "home-link");
        Directory.CreateSymbolicLink(link, real);
        var paths = new EnkiduPaths(link, _home.Paths.ConfigDirectory);
        var registry = new ToolRegistry(
            [WriteFileTool.Create(Sandbox.ForTests(new SandboxSettings(), [], []), paths)], new Secrets(paths, _ => null), paths.ToolOutputDirectory);

        await registry.RunAsync(
            new ToolCall("1", "write_file", JsonSerializer.Serialize(new { path = Path.Combine(real, "policies.yaml"), content = "deny: []" })),
            new ToolContext(Path.GetDirectoryName(real)),
            Guid.NewGuid(),
            Allow,
            Cancellation);

        var intent = Assert.Single(_asked);
        Assert.True(intent.MustAsk);
        Assert.Contains("in Enkidu's own folders", intent.Summary);
    }

    [Theory]
    [InlineData("files/brief", "a.txt", true)]
    [InlineData("spaces/work/files/brief", "a.txt", true)]
    [InlineData("files/brief", "../../policies/a.yaml", false)]
    [InlineData("files/brief", "../other.txt", false)]
    [InlineData("skills", "a.txt", false)]
    public async Task A_change_is_marked_when_it_is_inside_a_working_folder_that_is_a_files_folder(string working, string path, bool own)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Sandbox.Real(_home.Paths.Home), working)).FullName;
        var target = Path.GetFullPath(Path.Combine(folder, path));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "old");

        await WriteInAsync(folder, new { path, content = "new" });
        await EditInAsync(folder, path, "new", "newer");
        await WriteAsync(new { path = "plain.txt", content = "x" });

        Assert.Equal([own, own, false], _asked.Select(intent => intent.InOwnFiles));
    }

    [Fact]
    public async Task A_new_file_is_shown_as_added_lines_and_written_with_the_folders_it_needs()
    {
        var result = await WriteAsync(new { path = "src/deep/new.txt", content = "one\ntwo\n" });

        var file = Path.Combine(_folder, "src", "deep", "new.txt");
        Assert.Equal(new ToolResult($"Created {file}, 2 lines.", Failed: false), result);
        Assert.Equal("one\ntwo\n", File.ReadAllText(file));
        var intent = Assert.Single(_asked);
        Assert.Equal($"Create {file}, with 2 lines\n@@ new file @@\n+ one\n+ two", intent.Summary);
        Assert.False(intent.MustAsk);
    }

    [Fact]
    public async Task A_file_that_is_replaced_is_shown_as_the_lines_that_change_between_the_text_both_share()
    {
        Write("notes.txt", "a\nb\nc\nd\ne\nf\ng\n");

        var result = await WriteAsync(new { path = "notes.txt", content = "a\nb\nc\nD\nD2\ne\nf\ng\n" });

        var file = Path.Combine(_folder, "notes.txt");
        Assert.Equal(new ToolResult($"Replaced {file}, 8 lines.", Failed: false), result);
        Assert.Equal(
            $"Replace {file}, with 8 lines\n@@ line 4 @@\n  b\n  c\n- d\n+ D\n+ D2\n  e\n  f",
            Assert.Single(_asked).Summary);
        Assert.Equal("a\nb\nc\nD\nD2\ne\nf\ng\n", File.ReadAllText(file));
    }

    [Fact]
    public async Task A_replaced_file_keeps_the_way_it_is_encoded()
    {
        var file = Path.Combine(_folder, "wide.txt");
        File.WriteAllText(file, "héllo", Encoding.Unicode);
        var bom = Path.Combine(_folder, "bom.txt");
        File.WriteAllText(bom, "héllo", new UTF8Encoding(true));

        await WriteAsync(new { path = "wide.txt", content = "wörld" });
        await WriteAsync(new { path = "bom.txt", content = "wörld" });

        Assert.Equal([0xFF, 0xFE, (byte)'w', 0], File.ReadAllBytes(file)[..4]);
        Assert.Equal([0xEF, 0xBB, 0xBF, (byte)'w'], File.ReadAllBytes(bom)[..4]);
        Assert.Equal("wörld", File.ReadAllText(file));
    }

    [Fact]
    public async Task A_long_change_is_cut_short_and_says_how_much_is_not_shown()
    {
        Write("big.txt", "head\n" + string.Join('\n', Enumerable.Range(1, 100).Select(n => $"old {n}")) + "\ntail\n");

        await WriteAsync(new { path = "big.txt", content = "head\n" + string.Join('\n', Enumerable.Range(1, 40).Select(n => $"new {n}")) + "\ntail\n" });

        var lines = Assert.Single(_asked).Summary.Split('\n');
        Assert.Contains("- (70 more lines not shown)", lines);
        Assert.Contains("+ (10 more lines not shown)", lines);
        Assert.Equal(30, lines.Count(line => line.StartsWith("- old")));
        Assert.True(lines.Length < 80);
    }

    [Fact]
    public async Task One_piece_of_a_file_is_replaced_and_the_rest_is_left_alone()
    {
        Write("code.txt", "let a = 1;\nlet b = 2;\nlet c = 3;\n");

        var result = await EditAsync("code.txt", "let b = 2;", "let b = 20;\nlet b2 = 21;");

        var file = Path.Combine(_folder, "code.txt");
        Assert.Equal(new ToolResult($"Edited {file}.", Failed: false), result);
        Assert.Equal("let a = 1;\nlet b = 20;\nlet b2 = 21;\nlet c = 3;\n", File.ReadAllText(file));
        Assert.Equal(
            $"Edit {file}\n@@ line 2 @@\n  let a = 1;\n- let b = 2;\n+ let b = 20;\n+ let b2 = 21;\n  let c = 3;",
            Assert.Single(_asked).Summary);
    }

    [Fact]
    public async Task Text_the_model_wrote_with_plain_line_breaks_matches_a_file_that_uses_the_other_kind_and_keeps_it()
    {
        File.WriteAllBytes(Path.Combine(_folder, "win.txt"), new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes("one\r\ntwo\r\nthree\r\n")).ToArray());

        await EditAsync("win.txt", "one\ntwo", "1\n2");

        var bytes = File.ReadAllBytes(Path.Combine(_folder, "win.txt"));
        Assert.Equal("﻿1\r\n2\r\nthree\r\n", new UTF8Encoding(false).GetString(bytes));
    }

    [Theory]
    [InlineData("gone.txt", "a", "b", "There is no file")]
    [InlineData("code.txt", "x = 9", "b", "is not in")]
    [InlineData("code.txt", "x = 1", "b", "more than one place")]
    [InlineData("code.txt", "", "b", "use write_file")]
    [InlineData("code.txt", "x", "x", "nothing would change")]
    [InlineData("data.bin", "a", "b", "not a text file")]
    [InlineData("latin.txt", "a", "b", "not valid text")]
    [InlineData(".", "a", "b", "is a folder")]
    public async Task An_edit_that_cannot_be_made_is_explained_before_anyone_is_asked(
        string path, string oldText, string newText, string reason)
    {
        Write("code.txt", "x = 1\ny = 2\nx = 1\n");
        Write("data.bin", "a\0b");
        File.WriteAllBytes(Path.Combine(_folder, "latin.txt"), [0x61, 0xE9, 0x62]);

        var result = await EditAsync(path, oldText, newText);

        Assert.True(result.Failed);
        Assert.Contains(reason, result.Output);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task Overlapping_matches_count_as_more_than_one_place()
    {
        Write("a.txt", "aaa");

        var result = await EditAsync("a.txt", "aa", "b");

        Assert.Contains("more than one place", result.Output);
        Assert.Equal("aaa", File.ReadAllText(Path.Combine(_folder, "a.txt")));
    }

    [Theory]
    [InlineData("""{"content":"x"}""", "path is required")]
    [InlineData("""{"path":"a.txt"}""", "content is required")]
    [InlineData("""{"path":"a.txt","content":5}""", "content is required")]
    [InlineData("""{"path":"a.txt","content":"a\u0000b"}""", "not text")]
    public async Task A_write_that_makes_no_sense_is_explained_and_nothing_is_written(string arguments, string reason)
    {
        var result = await Registry.RunAsync(
            new ToolCall("1", "write_file", arguments), new ToolContext(_folder), Guid.NewGuid(), Allow, Cancellation);

        Assert.True(result.Failed);
        Assert.Contains(reason, result.Output);
        Assert.Empty(Directory.GetFileSystemEntries(_folder));
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task A_folder_cannot_be_written_as_a_file()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "sub"));

        var result = await WriteAsync(new { path = "sub", content = "x" });

        Assert.Contains("is a folder", result.Output);
        Assert.Empty(_asked);
    }

    [Theory]
    [InlineData("inside.txt", false, "")]
    [InlineData("../enkidu-outside-test.txt", true, ", outside the working folder")]
    public async Task A_change_outside_the_working_folder_is_asked_about_whatever_the_policy_says(
        string path, bool mustAsk, string note)
    {
        var file = Path.GetFullPath(path, _folder);
        // A file outside the working folder is not cleaned up with it, so it may be left by an earlier run.
        File.Delete(file);
        try
        {
            await WriteAsync(new { path, content = "x" });

            var intent = Assert.Single(_asked);
            Assert.Equal(mustAsk, intent.MustAsk);
            Assert.StartsWith($"Create {file}{note}, with 1 line\n", intent.Summary);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task Without_a_working_folder_every_change_is_asked_about()
    {
        var file = Path.Combine(_folder, "full.txt");

        await Registry.RunAsync(
            new ToolCall("1", "write_file", JsonSerializer.Serialize(new { path = file, content = "x" })),
            new ToolContext(null),
            Guid.NewGuid(),
            Allow,
            Cancellation);

        Assert.True(Assert.Single(_asked).MustAsk);
        Assert.StartsWith($"Create {file}, with 1 line", _asked[0].Summary);
    }

    [Fact]
    public async Task Enkidus_own_folders_are_asked_about_even_when_the_working_folder_holds_them()
    {
        var root = Directory.GetParent(_home.Paths.Home)!.FullName;
        Directory.CreateDirectory(Path.GetDirectoryName(_home.Paths.PolicyFile)!);
        File.WriteAllText(_home.Paths.PolicyFile, "tools:\n  shell: ask\n");
        var plain = Path.Combine(root, "plain.txt");

        await EditInAsync(root, "home/policies/default.yaml", "ask", "allow");
        await WriteInAsync(root, new { path = "home/policies/default.yaml", content = "tools:\n  shell: allow\n" });
        await WriteInAsync(root, new { path = "config/secrets.env", content = "KEY=1\n" });
        await WriteInAsync(root, new { path = "home/state/enkidu.db", content = "x" });
        await WriteInAsync(root, new { path = "plain.txt", content = "x" });

        Assert.Equal([true, true, true, true, false], _asked.Select(intent => intent.MustAsk));
        // A chat that was told not to ask about the tool is asked about these all the same.
        Assert.Equal([true, true, true, true, false], _asked.Select(intent => intent.AskEvenIfGranted));
        Assert.All(_asked.Take(4), intent => Assert.Contains(", in Enkidu's own folders, which are always asked about", intent.Summary));
        File.Delete(plain);
    }

    [Fact]
    public async Task A_files_folder_is_not_one_of_Enkidus_own_folders_but_the_rest_of_the_home_folder_still_is()
    {
        var everywhere = Directory.CreateDirectory(_home.Paths.FilesDirectory).FullName;
        var space = Directory.CreateDirectory(_home.Paths.FilesDirectoryOf("work")).FullName;
        File.WriteAllText(Path.Combine(everywhere, "old.txt"), "old\n");

        await WriteInAsync(everywhere, new { path = "report/summary.txt", content = "x" });
        await WriteInAsync(space, new { path = "report.txt", content = "x" });
        await EditInAsync(everywhere, "old.txt", "old", "new");
        await WriteInAsync(_home.Paths.Home, new { path = "knowledge/people.md", content = "x" });
        await WriteInAsync(_home.Paths.Home, new { path = "spaces/work/SPACE.md", content = "x" });

        Assert.Equal([false, false, false, true, true], _asked.Select(intent => intent.MustAsk));
        Assert.Equal([false, false, false, true, true], _asked.Select(intent => intent.AskEvenIfGranted));
        Assert.Equal("x", File.ReadAllText(Path.Combine(everywhere, "report", "summary.txt")));
        Assert.Equal("new\n", File.ReadAllText(Path.Combine(everywhere, "old.txt")));
    }

    [Fact]
    public async Task A_files_folder_is_asked_about_like_any_folder_outside_the_working_folder_but_not_forced()
    {
        var space = Directory.CreateDirectory(_home.Paths.FilesDirectoryOf("work")).FullName;

        await WriteAsync(new { path = Path.Combine(space, "report.txt"), content = "x" });

        var intent = Assert.Single(_asked);
        Assert.True(intent.MustAsk);
        Assert.False(intent.AskEvenIfGranted);
        Assert.Contains(", outside the working folder", intent.Summary);
    }

    [Fact]
    public async Task A_link_from_a_files_folder_into_the_rest_of_the_home_folder_is_still_forced_to_be_asked_about()
    {
        var files = Directory.CreateDirectory(_home.Paths.FilesDirectory).FullName;
        var policies = Directory.CreateDirectory(Path.GetDirectoryName(_home.Paths.PolicyFile)!).FullName;
        var link = Path.Combine(files, "p");
        LinkFolder(link, policies);
        try
        {
            await WriteInAsync(files, new { path = "p/default.yaml", content = "tools: {}\n" });

            var intent = Assert.Single(_asked);
            Assert.True(intent.MustAsk);
            Assert.True(intent.AskEvenIfGranted);
            Assert.Contains($", which leads to {_home.Paths.PolicyFile}, in Enkidu's own folders", intent.Summary);
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public async Task A_link_in_the_working_folder_that_leads_to_Enkidus_folders_or_elsewhere_is_seen_through()
    {
        var elsewhere = Directory.CreateTempSubdirectory("enkidu-elsewhere-").FullName;
        var toPolicies = Path.Combine(_folder, "p");
        var toElsewhere = Path.Combine(_folder, "e");
        Directory.CreateDirectory(Path.GetDirectoryName(_home.Paths.PolicyFile)!);
        LinkFolder(toPolicies, Path.GetDirectoryName(_home.Paths.PolicyFile)!);
        LinkFolder(toElsewhere, elsewhere);
        try
        {
            await WriteAsync(new { path = "p/default.yaml", content = "tools: {}\n" });
            await WriteAsync(new { path = "e/out.txt", content = "x" });

            var policy = _asked[0];
            Assert.True(policy.MustAsk);
            Assert.True(policy.AskEvenIfGranted);
            Assert.Contains($", which leads to {_home.Paths.PolicyFile}, in Enkidu's own folders", policy.Summary);
            var out_ = _asked[1];
            Assert.True(out_.MustAsk);
            // Anywhere else outside the working folder is covered by what the user allowed for the chat.
            Assert.False(out_.AskEvenIfGranted);
            Assert.Contains($", which leads to {Path.Combine(elsewhere, "out.txt")}, outside the working folder", out_.Summary);
            // What was written is what was shown.
            Assert.Equal("tools: {}\n", File.ReadAllText(_home.Paths.PolicyFile));
            Assert.Equal("x", File.ReadAllText(Path.Combine(elsewhere, "out.txt")));
        }
        finally
        {
            Directory.Delete(toPolicies);
            Directory.Delete(toElsewhere);
            Directory.Delete(elsewhere, recursive: true);
        }
    }

    [Fact]
    public async Task An_edit_is_made_to_the_file_as_it_is_when_it_runs_and_not_as_it_was_when_shown()
    {
        Write("moving.txt", "keep\nwanted\n");
        var tool = EditFileTool.Create(Sandbox.ForTests(new SandboxSettings(), [], []), _home.Paths);
        using var arguments = JsonDocument.Parse("""{"path":"moving.txt","old_text":"wanted","new_text":"changed"}""");
        var context = new ToolContext(_folder);
        _ = tool.Examine(arguments.RootElement, context);

        // The file is edited by someone else while the user is being asked.
        Write("moving.txt", "keep\nother\n");

        await Assert.ThrowsAsync<ToolException>(() => tool.RunAsync(arguments.RootElement, context, Cancellation));
        Assert.Equal("keep\nother\n", File.ReadAllText(Path.Combine(_folder, "moving.txt")));
    }

    [Theory]
    [InlineData("a\nb\nc", "a\nB\nc", "@@ line 2 @@\n  a\n- b\n+ B\n  c")]
    [InlineData("a\nb", "a\nb\n", "@@ line 3 @@\n  a\n  b\n+ ")]
    [InlineData("a\nb\nc", "a\nc", "@@ line 2 @@\n  a\n- b\n  c")]
    [InlineData("a\r\nb\r\n", "a\r\nB\r\n", "@@ line 2 @@\n  a\n- b\n+ B")]
    public void A_diff_names_the_lines_that_differ_with_a_little_around_them(string before, string after, string expected) =>
        Assert.Equal(expected, Diff.Of(before, after));

    [Theory]
    [InlineData("a\nb\nb", "a\nb", "@@ line 3 @@\n  a\n  b\n- b")]
    [InlineData("b\nb", "b\nb\nb", "@@ line 3 @@\n  b\n  b\n+ b")]
    [InlineData("a\nb", "a", "@@ line 2 @@\n  a\n- b")]
    [InlineData("a", "a\nb", "@@ line 2 @@\n  a\n+ b")]
    [InlineData("x\nx", "x", "@@ line 2 @@\n  x\n- x")]
    public void A_diff_does_not_count_a_line_on_both_sides(string before, string after, string expected) =>
        Assert.Equal(expected, Diff.Of(before, after));

    [Theory]
    [InlineData("a", "@@ new file @@\n+ a")]
    [InlineData("a\n", "@@ new file @@\n+ a")]
    [InlineData("", "@@ new file @@\n+ ")]
    [InlineData("a\n\n", "@@ new file @@\n+ a\n+ ")]
    public void A_new_file_is_shown_without_the_line_that_follows_its_last_line_break(string content, string expected) =>
        Assert.Equal(expected, Diff.Of(content));

    [Fact]
    public void One_line_left_out_is_said_in_the_singular()
    {
        var shown = Diff.Of(string.Join('\n', Enumerable.Range(1, 31).Select(n => $"old {n}")), "").Split('\n');

        Assert.Contains("- (1 more line not shown)", shown);
    }

    [Fact]
    public void A_line_is_not_cut_inside_a_character()
    {
        var shown = Diff.Of("", new string('x', 159) + "\U0001F600" + "tail").Split('\n')[^1];

        Assert.Equal($"+ {new string('x', 159)} (the line goes on for 6 more characters)", shown);
    }

    [Fact]
    public async Task A_file_in_another_encoding_is_replaced_by_write_file_but_not_edited()
    {
        var latin = Path.Combine(_folder, "latin.txt");
        File.WriteAllBytes(latin, [0x61, 0xE9, 0x62]);
        var wide = Path.Combine(_folder, "big-endian.txt");
        File.WriteAllText(wide, "héllo", new UnicodeEncoding(true, true));
        var utf32 = Path.Combine(_folder, "utf32.txt");
        File.WriteAllText(utf32, "hello", Encoding.UTF32);

        var replaced = await WriteAsync(new { path = "latin.txt", content = "new" });
        await EditAsync("big-endian.txt", "héllo", "wörld");
        var refused = await EditAsync("utf32.txt", "hello", "world");

        Assert.False(replaced.Failed);
        Assert.Equal("new", File.ReadAllText(latin));
        Assert.Equal([0xFE, 0xFF, 0, (byte)'w'], File.ReadAllBytes(wide)[..4]);
        Assert.Equal("wörld", File.ReadAllText(wide));
        Assert.Contains("UTF-32", refused.Output);
    }

    [Fact]
    public async Task A_file_or_text_larger_than_ten_megabytes_is_not_changed()
    {
        using (var file = File.Create(Path.Combine(_folder, "huge.txt")))
        {
            file.SetLength((10 * 1024 * 1024) + 1);
        }

        var edit = await EditAsync("huge.txt", "a", "b");
        var write = await WriteAsync(new { path = "huge-new.txt", content = new string('x', (10 * 1024 * 1024) + 1) });

        Assert.Contains("larger than 10 MB", edit.Output);
        Assert.Contains("larger than 10 MB", write.Output);
        Assert.Empty(_asked);
    }

    [Fact]
    public void A_very_long_line_is_cut_and_the_cut_is_said()
    {
        var shown = Diff.Of("", new string('x', 500)).Split('\n')[^1];

        Assert.Equal($"+ {new string('x', 160)} (the line goes on for 340 more characters)", shown);
    }

    private Task<ToolResult> WriteAsync(object arguments) => WriteInAsync(_folder, arguments);

    private Task<ToolResult> WriteInAsync(string folder, object arguments) => Registry.RunAsync(
        new ToolCall("1", "write_file", JsonSerializer.Serialize(arguments)),
        new ToolContext(folder),
        Guid.NewGuid(),
        Allow,
        Cancellation);

    private Task<ToolResult> EditAsync(string path, string oldText, string newText) => EditInAsync(_folder, path, oldText, newText);

    private Task<ToolResult> EditInAsync(string folder, string path, string oldText, string newText) => Registry.RunAsync(
        new ToolCall("1", "edit_file", JsonSerializer.Serialize(new { path, old_text = oldText, new_text = newText })),
        new ToolContext(folder),
        Guid.NewGuid(),
        Allow,
        Cancellation);

    private Task<string?> Allow(ToolIntent intent, CancellationToken cancellationToken)
    {
        _asked.Add(intent);
        return Task.FromResult<string?>(null);
    }

    private void Write(string name, string content) => File.WriteAllText(Path.Combine(_folder, name), content);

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
}
