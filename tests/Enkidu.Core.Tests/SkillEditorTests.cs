using Enkidu.Contracts;
using Enkidu.Core.Skills;
using Enkidu.Core.Spaces;
using Enkidu.Core.Team;

namespace Enkidu.Core.Tests;

public sealed class SkillEditorTests : IDisposable
{
    private readonly TemporaryStore _store = new();
    private readonly TeamEditor _editor;

    public SkillEditorTests() => _editor = new TeamEditor(_store.Paths, ["read_file"], TimeProvider.System, _store.Changes);

    public void Dispose() => _store.Dispose();

    private string Home(string path) => Path.Combine(_store.Paths.Home, path);

    private Guid Latest() => _store.Changes.List(null, null, 1)[0].Id;

    private void Create(string name = "tidy", string instructions = "Sort the files.") =>
        _editor.Make(editor => editor.Create(TeamKind.Skill, name, new(Description: "Tidy up.", Instructions: instructions)));

    [Fact]
    public void A_skill_is_made_as_a_file_the_loader_reads_back_with_no_id_and_is_undone()
    {
        Create();

        var skill = Assert.Single(SkillLibrary.Scan(_store.Paths).Skills);
        Assert.Equal(("tidy", "Tidy up.", "Sort the files."), (skill.Name, skill.Description, skill.Body));
        Assert.DoesNotContain("id:", File.ReadAllText(Home("skills/tidy/SKILL.md")));
        var made = _store.Changes.List(null, null, 1)[0];
        Assert.Equal((ChangeKinds.Skill, "Created the skill tidy"), (made.Kind, made.Summary));

        _store.Changes.Undo(made.Id);

        Assert.Empty(SkillLibrary.Scan(_store.Paths).Skills);
        Assert.False(Directory.Exists(Home("skills/tidy")));
    }

    [Fact]
    public void An_edit_changes_only_what_is_named_and_keeps_other_front_matter_and_the_files_beside_it()
    {
        Directory.CreateDirectory(Home("skills/tidy"));
        File.WriteAllText(Home("skills/tidy/SKILL.md"), "---\nname: tidy\ndescription: Tidy up.\nlicense: MIT\n---\nSort the files.\n");
        File.WriteAllText(Home("skills/tidy/sort.sh"), "echo sorted");
        var before = File.ReadAllText(Home("skills/tidy/SKILL.md"));

        _editor.Make(editor => editor.Edit(TeamKind.Skill, "tidy", new(Instructions: "Sort the files by date.")));

        var text = File.ReadAllText(Home("skills/tidy/SKILL.md"));
        Assert.Contains("license: MIT", text);
        Assert.Contains("description: Tidy up.", text);
        Assert.Contains("Sort the files by date.", text);
        Assert.Equal("echo sorted", File.ReadAllText(Home("skills/tidy/sort.sh")));

        _store.Changes.Undo(Latest());

        Assert.Equal(before, File.ReadAllText(Home("skills/tidy/SKILL.md")));
    }

    [Fact]
    public void A_rename_moves_the_whole_folder_and_the_name_in_the_file_and_is_undone()
    {
        Create();
        File.WriteAllText(Home("skills/tidy/sort.sh"), "echo sorted");

        _editor.Make(editor => editor.Edit(TeamKind.Skill, "tidy", new(Name: "sort")));

        Assert.Equal("sort", Assert.Single(SkillLibrary.Scan(_store.Paths).Skills).Name);
        Assert.True(File.Exists(Home("skills/sort/sort.sh")));
        Assert.False(Directory.Exists(Home("skills/tidy")));

        _store.Changes.Undo(Latest());

        Assert.Equal("tidy", Assert.Single(SkillLibrary.Scan(_store.Paths).Skills).Name);
        Assert.True(File.Exists(Home("skills/tidy/sort.sh")));
    }

    [Fact]
    public void A_removed_skill_moves_with_its_folder_into_removed_and_comes_back_with_an_undo()
    {
        Create();
        File.WriteAllText(Home("skills/tidy/sort.sh"), "echo sorted");

        var said = _editor.Make(editor => editor.Remove(TeamKind.Skill, "tidy"));

        Assert.StartsWith("Removed the skill tidy. Its folder is now removed/", said);
        Assert.Empty(SkillLibrary.Scan(_store.Paths).Skills);
        Assert.Single(Directory.GetFiles(Home("removed"), "sort.sh", SearchOption.AllDirectories));

        _store.Changes.Undo(Latest());

        Assert.True(File.Exists(Home("skills/tidy/sort.sh")));
        Assert.Single(SkillLibrary.Scan(_store.Paths).Skills);
    }

    [Fact]
    public void A_skill_of_a_space_is_written_in_the_space_and_recorded_for_it()
    {
        _editor.Make(editor => editor.Create(TeamKind.Space, "work", new(Description: "Work.")));
        var space = SpaceLibrary.Scan(_store.Paths).Spaces.Single().Id;

        _editor.Make(editor => editor.Create(TeamKind.Skill, "work:tidy", new(Description: "Tidy up.", Instructions: "Sort.")));

        Assert.True(File.Exists(Home("spaces/work/skills/tidy/SKILL.md")));
        Assert.Equal(("work", "tidy"), (Assert.Single(SkillLibrary.Scan(_store.Paths, "work").Skills).Space, "tidy"));
        var change = _store.Changes.List(ChangeKinds.Skill, null, 1)[0];
        Assert.Equal((space, "work"), (change.SpaceId, change.Space));
        Assert.Empty(SkillLibrary.Scan(_store.Paths).Skills);
    }

    [Theory]
    [InlineData("create", "tidy", "already a folder", ErrorCodes.AlreadyExists)]
    [InlineData("create", "Bad Name", "a name has", ErrorCodes.InvalidRequest)]
    [InlineData("create", "ghost:tidy", "no space named ghost", ErrorCodes.NotFound)]
    [InlineData("edit", "nothing", "no skill named nothing", ErrorCodes.NotFound)]
    [InlineData("rename-taken", "other", "taken", ErrorCodes.AlreadyExists)]
    [InlineData("remove", "nothing", "no skill named nothing", ErrorCodes.NotFound)]
    public void A_change_that_cannot_be_made_is_refused_and_leaves_the_files_and_the_log_alone(string action, string name, string message, string code)
    {
        Create();
        Create("other", "Other.");
        var rows = _store.Changes.List(null, null, 50).Count;

        var refused = Assert.Throws<TeamException>(() => _editor.Make(editor => action switch
        {
            "create" => editor.Create(TeamKind.Skill, name, new(Description: "d", Instructions: "i")),
            "edit" => editor.Edit(TeamKind.Skill, name, new(Description: "d")),
            "rename-taken" => editor.Edit(TeamKind.Skill, "tidy", new(Name: name)),
            _ => editor.Remove(TeamKind.Skill, name),
        }));

        Assert.Equal(code, refused.Code);
        Assert.Contains(message, refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(rows, _store.Changes.List(null, null, 50).Count);
        Assert.Equal(2, SkillLibrary.Scan(_store.Paths).Skills.Count);
    }

    [Theory]
    [InlineData("", "i", "A description is required")]
    [InlineData("d", "", "no instructions")]
    public void A_skill_the_loader_would_refuse_is_not_written(string description, string instructions, string reason)
    {
        var refused = Assert.Throws<TeamException>(() => _editor.Make(editor => editor.Create(
            TeamKind.Skill, "tidy", new(Description: description.Length == 0 ? null : description, Instructions: instructions.Length == 0 ? null : instructions))));

        Assert.Contains(reason, refused.Message);
        Assert.False(Directory.Exists(Home("skills/tidy")));
        Assert.Empty(_store.Changes.List(null, null, 10));
    }

    [Theory]
    [InlineData("tools")]
    [InlineData("lead")]
    [InlineData("model")]
    public void A_field_a_skill_does_not_have_is_refused(string field)
    {
        Create();
        DefinitionChange change = field switch
        {
            "tools" => new(Tools: ["read_file"]),
            "lead" => new(Lead: "x"),
            _ => new(Model: "p:m"),
        };

        var refused = Assert.Throws<TeamException>(() => _editor.Make(editor => editor.Edit(TeamKind.Skill, "tidy", change)));

        Assert.Contains("A skill has no", refused.Message);
    }

    [Fact]
    public void An_agent_that_goes_by_the_same_name_is_not_touched_by_a_skills_rename_or_removal_and_does_not_block_them()
    {
        _editor.Make(editor => editor.Create(TeamKind.Agent, "tidy", new(Description: "Agent.")));
        _editor.Make(editor => editor.Create(TeamKind.Agent, "boss", new(Description: "Boss.", DelegatesTo: ["tidy"])));
        Create();
        var boss = Home("agents/boss/AGENT.md");
        var before = File.ReadAllText(boss);

        var renamed = _editor.Make(editor => editor.Edit(TeamKind.Skill, "tidy", new(Name: "boss")));
        var removed = _editor.Make(editor => editor.Remove(TeamKind.Skill, "boss"));

        Assert.Equal("Renamed the skill tidy to boss.", renamed);
        Assert.DoesNotContain("still names it", removed);
        Assert.Equal(before, File.ReadAllText(boss));
    }

    [Fact]
    public void The_text_shown_for_a_new_skill_is_the_whole_file_and_nothing_is_written_by_planning()
    {
        var plan = _editor.Create(TeamKind.Skill, "tidy", new(Description: "Tidy up.", Instructions: "Sort the files."));

        Assert.StartsWith("Create skills/tidy/SKILL.md:\n@@ new file @@\n+ ---\n+ name: tidy\n+ description: Tidy up.\n+ ---\n", plan.Summary);
        Assert.Contains("+ Sort the files.", plan.Summary);
        Assert.False(Directory.Exists(Home("skills/tidy")));
    }
}
