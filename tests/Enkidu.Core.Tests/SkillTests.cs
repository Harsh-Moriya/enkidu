using Enkidu.Contracts;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;
using Enkidu.Core.Skills;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class SkillTests : IDisposable
{
    private readonly TemporaryHome _home = new();
    private readonly List<ToolIntent> _asked = [];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _home.Dispose();

    [Fact]
    public void Skills_are_read_in_name_order_with_their_description_on_one_line_and_other_fields_ignored()
    {
        Skill("b-second", "---\nname: b-second\ndescription: >\n  Does the second\n  thing.\nallowed-tools: [shell]\nmetadata:\n  author: me\n---\n\nStep one.\r\nStep two.\n");
        Skill("a-first", "---\r\nname: a-first\r\ndescription: Does the first thing.\r\n---\r\nBe brief.");
        Directory.CreateDirectory(Path.Combine(_home.Paths.SkillsDirectory, "assets"));
        File.WriteAllText(Path.Combine(_home.Paths.SkillsDirectory, "notes.md"), "not a skill");

        var scan = SkillLibrary.Scan(_home.Paths);

        Assert.Empty(scan.Problems);
        Assert.Equal(
            [("a-first", "Does the first thing.", "Be brief."), ("b-second", "Does the second thing.", "Step one.\nStep two.")],
            scan.Skills.Select(skill => (skill.Name, skill.Description, skill.Body)));
        Assert.Equal(Path.Combine(_home.Paths.SkillsDirectory, "a-first"), scan.Skills[0].Folder);
    }

    [Fact]
    public void Without_a_skills_folder_there_are_no_skills()
    {
        var scan = SkillLibrary.Scan(_home.Paths);

        Assert.Empty(scan.Skills);
        Assert.Empty(scan.Problems);
    }

    [Theory]
    [InlineData("just words", "must start with a --- block")]
    [InlineData("---\nname: x\ndescription: d\n", "must start with a --- block")]
    [InlineData("Intro\n---\nname: bad_Name\ndescription: d\n---\nBody", "must start with a --- block")]
    [InlineData("---\nname: [unclosed\n---\nBody", "not valid YAML")]
    [InlineData("---\ndescription: d\n---\nBody", "has no name")]
    [InlineData("---\nname: other\ndescription: d\n---\nBody", "The name \"other\" must be the same as the folder's, \"bad_Name\"")]
    [InlineData("---\nname: bad_Name\ndescription: d\n---\nBody", "lowercase letters, digits and single hyphens")]
    [InlineData("---\nname: bad_Name\n---\nBody", "lowercase letters, digits and single hyphens")]
    public void A_skill_that_cannot_be_used_is_left_out_with_the_reason(string content, string reason)
    {
        Skill("bad_Name", content);

        var scan = SkillLibrary.Scan(_home.Paths);

        Assert.Empty(scan.Skills);
        var problem = Assert.Single(scan.Problems);
        Assert.Equal("bad_Name", problem.Folder);
        Assert.Contains(reason, problem.Reason);
    }

    [Theory]
    [InlineData("---\nname: ok\n---\nBody", "has no description")]
    [InlineData("---\nname: ok\ndescription: ' '\n---\nBody", "has no description")]
    [InlineData("---\nname: ok\ndescription: d\n---\n \n", "holds no instructions")]
    public void A_skill_needs_a_description_and_instructions(string content, string reason)
    {
        Skill("ok", content);

        Assert.Contains(reason, Assert.Single(SkillLibrary.Scan(_home.Paths).Problems).Reason);
    }

    [Theory]
    [InlineData(1024, true)]
    [InlineData(1025, false)]
    public void A_description_may_be_a_thousand_and_twenty_four_characters(int length, bool usable)
    {
        Skill("long", $"---\nname: long\ndescription: {new string('d', length)}\n---\nBody");

        var scan = SkillLibrary.Scan(_home.Paths);

        Assert.Equal(usable, scan.Skills.Count == 1);
        Assert.Equal(usable, scan.Problems.Count == 0);
        Assert.All(scan.Problems, problem => Assert.Equal("The description is longer than 1024 characters.", problem.Reason));
    }

    [Theory]
    [InlineData(64, true)]
    [InlineData(65, false)]
    public void A_name_may_be_sixty_four_characters(int length, bool usable)
    {
        var name = new string('n', length);
        Skill(name, $"---\nname: {name}\ndescription: d\n---\nBody");

        Assert.Equal(usable, SkillLibrary.Scan(_home.Paths).Skills.Count == 1);
    }

    [Fact]
    public async Task A_skill_is_loaded_by_name_with_its_folder_and_an_unknown_one_lists_the_skills()
    {
        Skill("tidy", "---\nname: tidy\ndescription: Tidy up.\n---\nSort the files.");
        Skill("brief", "---\nname: brief\ndescription: Be short.\n---\nUse few words.");

        var loaded = await RunAsync("""{"name":" tidy "}""");
        var unknown = await RunAsync("""{"name":"nothing"}""");
        var missing = await RunAsync("{}");

        var folder = Path.Combine(_home.Paths.SkillsDirectory, "tidy");
        Assert.Equal(
            new ToolResult($"The skill tidy. Its folder is {folder}, and a file it names is there; read it with read_file and its full path.\n\nSort the files.", Failed: false),
            loaded);
        Assert.Equal(new ToolResult("There is no skill named nothing. The skills are brief, tidy.", Failed: true), unknown);
        Assert.Equal(new ToolResult("name is required: the skill to load.", Failed: true), missing);
        Assert.Equal("Load the skill tidy", _asked[0].Summary);
    }

    [Fact]
    public async Task With_no_skills_loading_one_says_so_and_a_skill_edited_since_is_read_again()
    {
        Assert.Equal(new ToolResult("There is no skill named x. There are no skills.", Failed: true), await RunAsync("""{"name":"x"}"""));

        Skill("x", "---\nname: x\ndescription: d\n---\nFirst.");
        Assert.EndsWith("First.", (await RunAsync("""{"name":"x"}""")).Output);
        Skill("x", "---\nname: x\ndescription: d\n---\nSecond.");
        Assert.EndsWith("Second.", (await RunAsync("""{"name":"x"}""")).Output);
    }

    [Fact]
    public void The_prompt_lists_the_skills_after_the_base_text_and_only_when_there_are_some()
    {
        var without = SystemPrompt.Build(_home.Paths, TimeProvider.System, null);
        Skill("tidy", "---\nname: tidy\ndescription: Tidy up.\n---\nSort the files.");
        Skill("brief", "---\nname: brief\ndescription: Be short.\n---\nUse few words.");
        File.WriteAllText(_home.Paths.InstructionsFile, "Answer in French.");

        var with = SystemPrompt.Build(_home.Paths, TimeProvider.System, null);

        Assert.DoesNotContain("# Skills", without);
        Assert.Contains("a skill that load_skill returns: the user wrote it, and you follow it.", without);
        Assert.Contains(
            "\n\n# Skills\n\nA skill holds the user's instructions for one kind of task. When a request fits one, "
            + "call load_skill with its name before you begin, and follow what it returns. The skills:\n- brief: Be short.\n- tidy: Tidy up."
            + "\n\n# Instructions from ENKIDU.md\n\nAnswer in French.",
            with);
    }

    [Fact]
    public async Task A_skills_own_files_are_read_without_asking_and_other_folders_still_are_asked_about()
    {
        Skill("tidy", "---\nname: tidy\ndescription: d\n---\nBody");
        var script = Path.Combine(_home.Paths.SkillsDirectory, "tidy", "run.txt");
        File.WriteAllText(script, "steps");
        var elsewhere = Path.Combine(_home.Paths.Home, "USER.md");
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(elsewhere, "private");
        var registry = new ToolRegistry(
            [ReadFileTool.Create(Sandbox.ForTests(new SandboxSettings(), [], []), _home.Paths.ToolOutputDirectory, _home.Paths.ConfigDirectory, _home.Paths.SkillsDirectoryOf)],
            new Secrets(_home.Paths, _ => null),
            _home.Paths.ToolOutputDirectory);
        // A space's skills are read without asking in a chat of that space, and asked about from anywhere else.
        var spaced = Path.Combine(_home.Paths.SkillsDirectoryOf("billing"), "invoice", "notes.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(spaced)!);
        File.WriteAllText(spaced, "notes");

        var read = await registry.RunAsync(Call("read_file", $$"""{"path":{{System.Text.Json.JsonSerializer.Serialize(script)}}}"""), new ToolContext(null), Guid.NewGuid(), Record, Cancellation);
        await registry.RunAsync(Call("read_file", $$"""{"path":{{System.Text.Json.JsonSerializer.Serialize(elsewhere)}}}"""), new ToolContext(null), Guid.NewGuid(), Record, Cancellation);
        var inSpace = await registry.RunAsync(Call("read_file", $$"""{"path":{{System.Text.Json.JsonSerializer.Serialize(spaced)}}}"""), new ToolContext(null, Space: "billing"), Guid.NewGuid(), Record, Cancellation);
        await registry.RunAsync(Call("read_file", $$"""{"path":{{System.Text.Json.JsonSerializer.Serialize(spaced)}}}"""), new ToolContext(null, Space: "other"), Guid.NewGuid(), Record, Cancellation);
        await registry.RunAsync(Call("read_file", $$"""{"path":{{System.Text.Json.JsonSerializer.Serialize(script)}}}"""), new ToolContext(null, Space: "billing"), Guid.NewGuid(), Record, Cancellation);

        Assert.Equal(("steps", "notes"), (read.Output, inSpace.Output));
        Assert.Equal([false, true, false, true, false], _asked.Select(intent => intent.MustAsk));
    }

    private void Skill(string folder, string content)
    {
        var directory = Path.Combine(_home.Paths.SkillsDirectory, folder);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, SkillLibrary.FileName), content);
    }

    private Task<ToolResult> RunAsync(string arguments) =>
        new ToolRegistry([LoadSkillTool.Create(_home.Paths)], new Secrets(_home.Paths, _ => null), _home.Paths.ToolOutputDirectory)
            .RunAsync(Call("load_skill", arguments), new ToolContext(null), Guid.NewGuid(), Record, Cancellation);

    private Task<string?> Record(ToolIntent intent, CancellationToken cancellationToken)
    {
        _asked.Add(intent);
        return Task.FromResult<string?>(null);
    }

    private static ToolCall Call(string tool, string arguments) => new("call-1", tool, arguments);
}
