using System.Text.Json;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class FileBoundaryTests : IDisposable
{
    private readonly TemporaryHome _home = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("enkidu-work-").FullName;
    private readonly string _elsewhere = Directory.CreateTempSubdirectory("enkidu-elsewhere-").FullName;
    private readonly string _listed = Directory.CreateTempSubdirectory("enkidu-listed-").FullName;

    /// <summary>What each call that was examined said it would do, and so was put to the user.</summary>
    private readonly List<ToolIntent> _asked = [];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    // A sandbox as found on a Linux computer where bwrap works, with one folder the user listed as readable.
    private Sandbox Working => Sandbox.ForTests(
        new SandboxSettings(ReadOnly: [_listed]), [_home.Paths.Home, _home.Paths.ConfigDirectory], []);

    // The same, with the files folders open, as the service has them.
    private Sandbox WithFiles => Sandbox.ForTests(
        new SandboxSettings(), [_home.Paths.Home, _home.Paths.ConfigDirectory], [], opened: _home.Paths.IsInFiles);

    private Sandbox Missing => Sandbox.ForTests(
        new SandboxSettings(), [_home.Paths.Home, _home.Paths.ConfigDirectory], [], unavailable: "bwrap is not installed.");

    public void Dispose()
    {
        _home.Dispose();
        foreach (var folder in new[] { _folder, _elsewhere, _listed })
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("read_file")]
    [InlineData("write_file")]
    [InlineData("edit_file")]
    public async Task A_path_outside_the_working_folder_is_refused_without_a_question_where_programs_are_confined(string tool)
    {
        var file = Path.Combine(_elsewhere, "notes.txt");
        File.WriteAllText(file, "private");

        var result = await RunAsync(Working, tool, Arguments(tool, file), SandboxMode.Auto);

        Assert.True(result.Failed);
        Assert.Contains($"{file} is outside the working folder", result.Output);
        Assert.DoesNotContain("which leads to", result.Output);
        Assert.Contains(tool == "read_file" ? "read only that folder" : "change only files in it", result.Output);
        Assert.Empty(_asked);
        Assert.Equal("private", File.ReadAllText(file));
    }

    [Fact]
    public async Task A_relative_path_that_climbs_out_of_the_working_folder_is_refused_too()
    {
        var result = await RunAsync(Working, "read_file", new { path = $"..{Path.DirectorySeparatorChar}{Path.GetFileName(_elsewhere)}" }, SandboxMode.Auto);

        Assert.True(result.Failed);
        Assert.Contains("is outside the working folder", result.Output);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task The_working_folder_is_read_and_changed_without_a_question_where_programs_are_confined()
    {
        File.WriteAllText(Path.Combine(_folder, "notes.txt"), "one\n");

        var read = await RunAsync(Working, "read_file", new { path = "notes.txt" }, SandboxMode.Auto);
        var written = await RunAsync(Working, "write_file", new { path = "made.txt", content = "two\n" }, SandboxMode.Auto);
        var edited = await RunAsync(Working, "edit_file", new { path = "notes.txt", old_text = "one", new_text = "three" }, SandboxMode.Auto);

        Assert.Equal(new ToolResult("one\n", Failed: false), read);
        Assert.False(written.Failed, written.Output);
        Assert.False(edited.Failed, edited.Output);
        Assert.Equal("two\n", File.ReadAllText(Path.Combine(_folder, "made.txt")));
        Assert.Equal("three\n", File.ReadAllText(Path.Combine(_folder, "notes.txt")));
        Assert.All(_asked, intent => Assert.False(intent.MustAsk));
    }

    [Fact]
    public async Task Skills_kept_tool_output_and_listed_folders_can_be_read_and_the_listed_ones_cannot_be_changed()
    {
        var skill = Path.Combine(_home.Paths.SkillsDirectoryOf(null), "review", "SKILL.md");
        var kept = Path.Combine(_home.Paths.ToolOutputDirectory, "output.txt");
        var listed = Path.Combine(_listed, "tools.txt");
        foreach (var file in new[] { skill, kept, listed })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "readable");
        }

        foreach (var file in new[] { skill, kept, listed })
        {
            Assert.Equal("readable", (await RunAsync(Working, "read_file", new { path = file }, SandboxMode.Auto)).Output);
        }

        var changed = await RunAsync(Working, "write_file", new { path = listed, content = "changed" }, SandboxMode.Auto);
        var changedSkill = await RunAsync(Working, "write_file", new { path = skill, content = "changed" }, SandboxMode.Auto);
        Assert.True(changed.Failed);
        Assert.True(changedSkill.Failed);
        Assert.Equal("readable", File.ReadAllText(listed));
        Assert.Equal("readable", File.ReadAllText(skill));
    }

    [Theory]
    [InlineData("read_file")]
    [InlineData("write_file")]
    public async Task Enkidus_own_folders_and_secrets_are_refused_even_inside_the_working_folder(string tool)
    {
        Directory.CreateDirectory(_home.Paths.ConfigDirectory);
        File.WriteAllText(_home.Paths.SecretsFile, "KEY=sk-very-secret-value\n");
        var inside = Path.GetDirectoryName(_home.Paths.Home)!;

        var secrets = await RunAsync(Working, tool, Arguments(tool, _home.Paths.SecretsFile), SandboxMode.Auto, working: inside);

        Assert.True(secrets.Failed);
        Assert.Contains("is in Enkidu's own folders", secrets.Output);
        Assert.DoesNotContain("sk-very-secret-value", secrets.Output);
        Assert.Empty(_asked);
    }

    [Theory]
    [InlineData("read_file")]
    [InlineData("write_file")]
    [InlineData("edit_file")]
    public async Task A_chat_working_in_a_files_folder_keeps_to_it_and_reaches_nothing_else_of_Enkidus_home(string tool)
    {
        var files = Directory.CreateDirectory(_home.Paths.FilesDirectoryOf("work")).FullName;
        var made = Path.Combine(files, "notes.txt");
        File.WriteAllText(made, "private");
        Directory.CreateDirectory(Path.GetDirectoryName(_home.Paths.PolicyFile)!);
        File.WriteAllText(_home.Paths.PolicyFile, "private");

        var inside = await RunAsync(WithFiles, tool, Arguments(tool, made), SandboxMode.Auto, working: files);
        var policy = await RunAsync(WithFiles, tool, Arguments(tool, _home.Paths.PolicyFile), SandboxMode.Auto, working: files);
        var other = await RunAsync(
            WithFiles, tool, Arguments(tool, Path.Combine(_home.Paths.FilesDirectoryOf("play"), "x.txt")), SandboxMode.Auto, working: files);

        Assert.False(inside.Failed);
        Assert.True(policy.Failed);
        Assert.Contains("is in Enkidu's own folders", policy.Output);
        Assert.Equal("private", File.ReadAllText(_home.Paths.PolicyFile));
        Assert.True(other.Failed);
        Assert.Contains("is outside the working folder", other.Output);
    }

    [Fact]
    public async Task A_chat_without_a_working_folder_reaches_only_what_may_always_be_read()
    {
        var kept = Path.Combine(_home.Paths.ToolOutputDirectory, "output.txt");
        Directory.CreateDirectory(_home.Paths.ToolOutputDirectory);
        File.WriteAllText(kept, "readable");
        var elsewhere = Path.Combine(_elsewhere, "notes.txt");
        File.WriteAllText(elsewhere, "private");

        Assert.Equal("readable", (await RunAsync(Working, "read_file", new { path = kept }, SandboxMode.Auto, working: null)).Output);
        var refused = await RunAsync(Working, "read_file", new { path = elsewhere }, SandboxMode.Auto, working: null);

        Assert.True(refused.Failed);
        Assert.Contains("is outside the working folder", refused.Output);
    }

    [Theory]
    [InlineData("read_file")]
    [InlineData("write_file")]
    public async Task A_link_in_the_working_folder_that_leads_out_is_refused_as_what_it_leads_to(string tool)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs more rights on Windows.");
        var target = Path.Combine(_elsewhere, "notes.txt");
        File.WriteAllText(target, "private");
        var link = Path.Combine(_folder, "notes.txt");
        File.CreateSymbolicLink(link, target);

        var result = await RunAsync(Working, tool, Arguments(tool, "notes.txt"), SandboxMode.Auto);

        Assert.True(result.Failed);
        Assert.Contains($", which leads to {target}", result.Output);
        Assert.Equal("private", File.ReadAllText(target));
    }

    [Theory]
    [InlineData("read_file")]
    [InlineData("write_file")]
    public async Task Enkidus_secrets_are_refused_by_where_a_link_to_their_folder_really_leads(string tool)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs more rights on Windows.");
        var real = Directory.CreateDirectory(Path.Combine(Sandbox.Real(_elsewhere), "dotfiles", "enkidu")).FullName;
        var link = Path.Combine(_elsewhere, "config-link");
        Directory.CreateSymbolicLink(link, real);
        File.WriteAllText(Path.Combine(real, "secrets.env"), "KEY=sk-very-secret-value\n");
        var paths = new EnkiduPaths(_home.Paths.Home, link);
        var sandbox = Sandbox.ForTests(new SandboxSettings(), [paths.Home, link], []);

        var result = await RunAsync(
            sandbox, tool, Arguments(tool, Path.Combine(real, "secrets.env")), SandboxMode.Auto, working: Path.GetDirectoryName(real), paths: paths);

        Assert.True(result.Failed);
        Assert.Contains("is in Enkidu's own folders", result.Output);
        Assert.DoesNotContain("sk-very-secret-value", result.Output);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task Where_nothing_is_confined_the_secrets_are_still_always_asked_about_by_where_a_link_really_leads()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs more rights on Windows.");
        var real = Directory.CreateDirectory(Path.Combine(Sandbox.Real(_elsewhere), "dotfiles", "enkidu")).FullName;
        var link = Path.Combine(_elsewhere, "config-link");
        Directory.CreateSymbolicLink(link, real);
        File.WriteAllText(Path.Combine(real, "secrets.env"), "KEY=value\n");
        var paths = new EnkiduPaths(_home.Paths.Home, link);

        await RunAsync(Working, "read_file", new { path = Path.Combine(real, "secrets.env") }, mode: null, working: Path.GetDirectoryName(real), paths: paths);

        var question = Assert.Single(_asked);
        Assert.True(question.MustAsk);
        Assert.True(question.AskEvenIfGranted);
        Assert.Contains("holds Enkidu's secrets", question.Summary);
    }

    [Fact]
    public async Task A_working_folder_that_is_a_link_can_be_used_by_the_path_the_shell_shows_for_it()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs more rights on Windows.");
        var real = Directory.CreateDirectory(Path.Combine(Sandbox.Real(_elsewhere), "project")).FullName;
        var link = Path.Combine(_elsewhere, "project-link");
        Directory.CreateSymbolicLink(link, real);

        var written = await RunAsync(Working, "write_file", new { path = Path.Combine(real, "made.txt"), content = "hi" }, SandboxMode.Auto, working: link);
        var read = await RunAsync(Working, "read_file", new { path = Path.Combine(real, "made.txt") }, SandboxMode.Auto, working: link);

        Assert.False(written.Failed, written.Output);
        Assert.Equal("hi", read.Output);
    }

    [Fact]
    public async Task Under_required_the_file_tools_keep_to_the_folder_even_where_nothing_can_confine_programs()
    {
        var file = Path.Combine(_elsewhere, "notes.txt");
        File.WriteAllText(file, "private");

        var result = await RunAsync(Missing, "read_file", new { path = file }, SandboxMode.Required);

        Assert.True(result.Failed);
        Assert.Contains("is outside the working folder", result.Output);
        Assert.Empty(_asked);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(SandboxMode.Off, false)]
    [InlineData(SandboxMode.Auto, true)]
    public async Task A_path_outside_is_asked_about_as_before_where_programs_are_not_confined(SandboxMode? mode, bool sandboxMissing)
    {
        var file = Path.Combine(_elsewhere, "notes.txt");
        File.WriteAllText(file, "outside");

        var result = await RunAsync(sandboxMissing ? Missing : Working, "read_file", new { path = file }, mode);

        Assert.Equal(new ToolResult("outside", Failed: false), result);
        var question = Assert.Single(_asked);
        Assert.True(question.MustAsk);
        Assert.EndsWith(", outside the working folder", question.Summary);
    }

    [Fact]
    public async Task An_installed_file_is_read_but_not_changed_where_programs_are_confined()
    {
        var program = Path.Combine(Sandbox.Real(_folder), "enkidu");
        File.WriteAllText(program, "private");
        var sandbox = Sandbox.ForTests(
            new SandboxSettings(), [_home.Paths.Home, _home.Paths.ConfigDirectory], [], installed: [program]);
        var paths = new List<string> { program };
        if (!OperatingSystem.IsWindows())
        {
            var link = Path.Combine(_folder, "link");
            File.CreateSymbolicLink(link, program);
            paths.Add(link);
        }

        var read = await RunAsync(sandbox, "read_file", Arguments("read_file", program), SandboxMode.Auto);

        Assert.Equal(new ToolResult("private", Failed: false), read);
        foreach (var path in paths)
        {
            foreach (var tool in new[] { "write_file", "edit_file" })
            {
                var changed = await RunAsync(sandbox, tool, Arguments(tool, path), SandboxMode.Auto);

                Assert.True(changed.Failed);
                Assert.Contains("Enkidu's own program, service file or extensions", changed.Output);
            }
        }

        Assert.Equal("private", File.ReadAllText(program));
        Assert.Single(_asked);
        // Where the chat is not confined, it is a file like any other in the working folder.
        var unconfined = await RunAsync(sandbox, "write_file", Arguments("write_file", program), SandboxMode.Off);
        Assert.False(unconfined.Failed, unconfined.Output);
    }

    [Fact]
    public async Task A_protected_folder_is_not_written_into_where_programs_are_confined()
    {
        var extensions = Directory.CreateDirectory(Path.Combine(Sandbox.Real(_folder), "extensions")).FullName;
        var sandbox = Sandbox.ForTests(
            new SandboxSettings(), [_home.Paths.Home, _home.Paths.ConfigDirectory], [], installed: [extensions]);
        var planted = Path.Combine(extensions, "planted.dll");

        var written = await RunAsync(sandbox, "write_file", Arguments("write_file", planted), SandboxMode.Auto);

        Assert.True(written.Failed);
        Assert.Contains("Enkidu's own program, service file or extensions", written.Output);
        Assert.False(File.Exists(planted));
    }

    private static object Arguments(string tool, string path) => tool switch
    {
        "read_file" => new { path },
        "write_file" => new { path, content = "changed" },
        _ => new { path, old_text = "private", new_text = "changed" },
    };

    private Task<ToolResult> RunAsync(
        Sandbox sandbox, string tool, object arguments, SandboxMode? mode, string? working = "", EnkiduPaths? paths = null)
    {
        paths ??= _home.Paths;
        var registry = new ToolRegistry(
            [
                ReadFileTool.Create(sandbox, paths.ToolOutputDirectory, paths.ConfigDirectory, paths.SkillsDirectoryOf),
                WriteFileTool.Create(sandbox, paths),
                EditFileTool.Create(sandbox, paths),
            ],
            new Secrets(_home.Paths, _ => null),
            _home.Paths.ToolOutputDirectory);
        return registry.RunAsync(
            new ToolCall("1", tool, JsonSerializer.Serialize(arguments)),
            new ToolContext(working == "" ? _folder : working, Sandbox: mode is { } set ? new SandboxRule(set, Network: false) : null),
            Guid.NewGuid(),
            (intent, _) =>
            {
                _asked.Add(intent);
                return Task.FromResult<string?>(null);
            },
            Cancellation);
    }
}
