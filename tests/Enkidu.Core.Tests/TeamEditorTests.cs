using Enkidu.Contracts;
using Enkidu.Core.Agents;
using Enkidu.Core.Spaces;
using Enkidu.Core.Team;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class TeamEditorTests : IDisposable
{
    // Given already, so that reading the agents adds nothing to the file.
    private const string Id = "id: 01a25000-0000-7000-8000-000000000001";

    private readonly TemporaryStore _store = new();
    private readonly TeamEditor _editor;

    public TeamEditorTests() => _editor = new TeamEditor(_store.Paths, ["read_file", "shell", "web_search"], TimeProvider.System, _store.Changes);

    public void Dispose() => _store.Dispose();

    private EnkiduPaths Paths => _store.Paths;

    [Fact]
    public void A_space_and_an_agent_of_it_are_written_as_they_are_read_back()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Paths.Home, "billing code")).FullName;

        Create(TeamKind.Space, "billing", new(Description: "yes: # not a comment\nsecond line", WorkingFolder: folder, Instructions: "Run the tests.\n---\nThen say."));
        Create(TeamKind.Agent, "billing:true", new(
            Description: "null", Model: "openrouter:some/model", Reasoning: "off", Tools: [], DelegatesTo: ["enkidu"]));
        Edit(TeamKind.Space, "billing", new(Lead: "true"));

        var space = Assert.Single(SpaceLibrary.Scan(Paths).Spaces);
        var agent = AgentLibrary.Scan(Paths, "billing").Agents.Single(found => found.Space == "billing");
        Assert.Equal(("yes: # not a comment second line", folder, "true", "Run the tests.\n---\nThen say."), (space.Description, space.WorkingFolder, space.Lead, space.Body));
        Assert.Equal(("true", "null", "openrouter:some/model", "off"), (agent.Name, agent.Description, agent.Model, agent.Reasoning));
        Assert.Empty(agent.Tools!);
        Assert.Equal(["enkidu"], agent.DelegatesTo);
        Assert.NotEqual(Guid.Empty, agent.Id);
    }

    [Theory]
    [InlineData(TeamKind.Space, "../elsewhere", "d", null, null, null, "lowercase letters")]
    [InlineData(TeamKind.Space, "none", "d", null, null, null, "cannot be named none")]
    [InlineData(TeamKind.Space, "x", "  ", null, null, null, "description is required")]
    [InlineData(TeamKind.Space, "x", "d", "nobody", null, null, "no agent named nobody")]
    [InlineData(TeamKind.Space, "x", "d", null, "relative", null, "full path of a folder that exists")]
    [InlineData(TeamKind.Space, "x", "d", null, null, "read_file", "A space has no tools")]
    [InlineData(TeamKind.Agent, "x", "d", null, null, "teleport", "no tool named teleport")]
    [InlineData(TeamKind.Agent, "nowhere:x", "d", null, null, null, "no space named nowhere")]
    [InlineData(TeamKind.Agent, "x:y:z", "d", null, null, null, "lowercase letters")]
    [InlineData(TeamKind.Agent, "enkidu", "d", null, null, null, "already a folder")]
    public void What_cannot_be_created_writes_nothing(
        TeamKind kind, string name, string description, string? lead, string? folder, string? tool, string reason)
    {
        Directory.CreateDirectory(Path.Combine(Paths.AgentsDirectory, "enkidu"));
        var before = Everything();

        var refused = Assert.Throws<TeamException>(() => Create(
            kind, name, new(Description: description, Lead: lead, WorkingFolder: folder, Tools: tool is null ? null : [tool])));

        Assert.Contains(reason, refused.Message);
        Assert.Equal(before, Everything());
    }

    [Fact]
    public void An_edit_writes_only_what_it_names_and_keeps_the_users_own_lines()
    {
        var file = WriteFile(
            Path.Combine(Paths.AgentsDirectory, "writer", "AGENT.md"),
            $"---\r\n{Id}\r\n# mine\r\nname: writer\r\ndescription: >\r\n  Old\r\n  words.\r\ntools:\r\n- shell\r\n\r\n- read_file\r\n# kept\r\ncolor: blue\r\nmodel: a:b\r\n---\r\nBody.\r\n");

        Edit(TeamKind.Agent, "writer", new(Description: "New words.", Tools: ["web_search"], Unset: ["model"]));

        Assert.Equal(
            $"---\r\n{Id}\r\n# mine\r\nname: writer\r\ndescription: New words.\r\ntools:\r\n- web_search\r\n# kept\r\ncolor: blue\r\n---\r\nBody.\r\n",
            File.ReadAllText(file));
    }

    // The sandbox is the user's to set by hand, as the policy is: no change can name it, and an edit leaves it alone.
    [Fact]
    public void An_edit_keeps_a_spaces_sandbox_settings_and_no_change_can_set_them()
    {
        var file = WriteFile(
            Path.Combine(Paths.SpacesDirectory, "work", "SPACE.md"),
            $"---\n{Id}\nname: work\ndescription: Old.\nsandbox: required\nsandbox_network: false\n---\nBody.\n");

        Edit(TeamKind.Space, "work", new(Description: "New."));

        Assert.Equal($"---\n{Id}\nname: work\ndescription: New.\nsandbox: required\nsandbox_network: false\n---\nBody.\n", File.ReadAllText(file));
        var space = Space("work");
        Assert.Equal((SandboxMode.Required, false), (space.Sandbox, space.SandboxNetwork));
        Assert.DoesNotContain(typeof(DefinitionChange).GetProperties(), property => property.Name.Contains("Sandbox", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData($"---\n{Id}\nname: writer\ndescription: d\n\"model\": a:b\n---\n", "cannot be changed safely")]
    [InlineData("no front matter\n", "Mend it by hand")]
    public void A_file_that_cannot_be_changed_safely_is_left_as_it_is(string content, string reason)
    {
        var file = WriteFile(Path.Combine(Paths.AgentsDirectory, "writer", "AGENT.md"), content);

        var refused = Assert.Throws<TeamException>(() => Edit(TeamKind.Agent, "writer", new(Model: "c:d")));

        Assert.Contains(reason, refused.Message);
        Assert.Equal(content, File.ReadAllText(file));
    }

    [Theory]
    [InlineData("""{}""", "Say what to change")]
    [InlineData("""{"unset":["description"]}""", "cannot be unset")]
    [InlineData("""{"model":"a:b","unset":["model"]}""", "set and unset at once")]
    [InlineData("""{"model":"nocolon"}""", "provider:model")]
    [InlineData("""{"name":"other","model":"a:b"}""", "Rename on its own")]
    [InlineData("""{"description":"d"}""", "how it is already")]
    public void An_edit_that_makes_no_sense_is_refused(string change, string reason)
    {
        Create(TeamKind.Agent, "writer", new(Description: "d"));

        var refused = Assert.Throws<TeamException>(() => Edit(
            TeamKind.Agent, "writer", System.Text.Json.JsonSerializer.Deserialize(change, ContractsJsonContext.Default.DefinitionChange)!));

        Assert.Contains(reason, refused.Message);
    }

    [Fact]
    public void Renaming_an_agent_keeps_its_id_and_changes_what_names_it()
    {
        Create(TeamKind.Space, "billing", new(Description: "d"));
        Create(TeamKind.Space, "home", new(Description: "d"));
        Create(TeamKind.Agent, "writer", new(Description: "d"));
        Create(TeamKind.Agent, "billing:writer", new(Description: "d"));
        Create(TeamKind.Agent, "billing:planner", new(Description: "d", DelegatesTo: ["writer"]));
        Create(TeamKind.Agent, "planner", new(Description: "d", DelegatesTo: ["writer"]));
        Edit(TeamKind.Space, "billing", new(Lead: "writer"));
        Edit(TeamKind.Space, "home", new(Lead: "writer"));
        var id = Agent("writer").Id;

        Edit(TeamKind.Agent, "writer", new(Name: "scribe"));

        Assert.Equal(id, Agent("scribe").Id);
        // In billing the name means billing's own writer, which was not renamed.
        Assert.Equal(("writer", "scribe"), (Space("billing").Lead, Space("home").Lead));
        Assert.Equal(["writer"], Agent("billing:planner").DelegatesTo);
        // Outside a space it could mean either, so both are named.
        Assert.Equal(["writer", "scribe"], Agent("planner").DelegatesTo);

        Edit(TeamKind.Agent, "billing:writer", new(Name: "clerk"));

        Assert.Equal("clerk", Space("billing").Lead);
        Assert.Equal(["clerk"], Agent("billing:planner").DelegatesTo);
        Assert.Equal(["clerk", "scribe"], Agent("planner").DelegatesTo);
    }

    [Fact]
    public void Renaming_a_space_takes_its_folder_and_changes_who_may_hand_to_it()
    {
        Create(TeamKind.Space, "billing", new(Description: "d"));
        Create(TeamKind.Agent, "billing:clerk", new(Description: "d", DelegatesToSpaces: ["billing"]));
        Create(TeamKind.Agent, "planner", new(Description: "d", DelegatesToSpaces: ["billing"]));
        var id = Space("billing").Id;

        Edit(TeamKind.Space, "billing", new(Name: "money"));

        Assert.Equal(id, Space("money").Id);
        Assert.Equal(["money"], Agent("planner").DelegatesToSpaces);
        Assert.Equal(["money"], Agent("money:clerk").DelegatesToSpaces);
        Assert.False(Directory.Exists(Path.Combine(Paths.SpacesDirectory, "billing")));
    }

    [Theory]
    [InlineData("enkidu", "other", "cannot be renamed or removed")]
    [InlineData("writer", "enkidu", "is taken")]
    [InlineData("writer", "clerk", "is taken")]
    [InlineData("writer", "Not A Name", "lowercase letters")]
    public void A_rename_that_would_confuse_who_is_meant_is_refused(string name, string newName, string reason)
    {
        Create(TeamKind.Space, "billing", new(Description: "d"));
        Create(TeamKind.Agent, "writer", new(Description: "d"));
        Create(TeamKind.Agent, "billing:clerk", new(Description: "d"));
        var before = Everything();

        var refused = Assert.Throws<TeamException>(() => Edit(TeamKind.Agent, name, new(Name: newName)));

        Assert.Contains(reason, refused.Message);
        Assert.Equal(before, Everything());
    }

    [Fact]
    public void Removing_moves_the_folder_aside_with_all_in_it_and_says_what_still_names_it()
    {
        Create(TeamKind.Space, "billing", new(Description: "d"));
        Create(TeamKind.Agent, "writer", new(Description: "d"));
        Create(TeamKind.Agent, "planner", new(Description: "d", DelegatesTo: ["writer"], DelegatesToSpaces: ["billing"]));
        Edit(TeamKind.Space, "billing", new(Lead: "writer"));
        WriteFile(Path.Combine(Paths.AgentsDirectory, "writer", "policy.yaml"), "tools:\n  shell: deny\n");

        var agent = _editor.Make(editor => editor.Remove(TeamKind.Agent, "writer"));
        var space = _editor.Make(editor => editor.Remove(TeamKind.Space, "billing"));

        Assert.Contains("lead in spaces/billing/SPACE.md still names it.", agent);
        Assert.Contains("delegates_to in agents/planner/AGENT.md still names it.", agent);
        Assert.Contains("delegates_to_spaces in agents/planner/AGENT.md still names it.", space);
        var removed = Directory.GetDirectories(Path.Combine(Paths.Home, "removed")).Order().ToArray();
        Assert.EndsWith("-agent-writer", removed[0]);
        Assert.EndsWith("-space-billing", removed[1]);
        Assert.Equal("tools:\n  shell: deny\n", File.ReadAllText(Path.Combine(removed[0], "policy.yaml")));
        Assert.True(File.Exists(Path.Combine(removed[1], "SPACE.md")));
        Assert.Empty(SpaceLibrary.Scan(Paths).Spaces);
        Assert.Throws<TeamException>(() => _editor.Make(editor => editor.Remove(TeamKind.Agent, "writer")));
    }

    [Fact]
    public void A_name_in_a_space_is_weighed_against_what_it_could_mean_there()
    {
        Create(TeamKind.Space, "billing", new(Description: "d"));
        Create(TeamKind.Space, "home", new(Description: "d"));
        Create(TeamKind.Agent, "writer", new(Description: "d"));
        Create(TeamKind.Agent, "home:cook", new(Description: "d"));
        Create(TeamKind.Agent, "billing:clerk", new(Description: "d"));
        // One of the user's own agents works in any space, so it may name a space's.
        Create(TeamKind.Agent, "planner", new(Description: "d", DelegatesTo: ["clerk"]));

        var taken = Assert.Throws<TeamException>(() => Edit(TeamKind.Agent, "billing:clerk", new(Name: "writer")));
        Edit(TeamKind.Agent, "billing:clerk", new(Name: "cook"));

        Assert.Equal(ErrorCodes.AlreadyExists, taken.Code);
        Assert.Equal("cook", Agent("billing:cook").Name);
    }

    [Theory]
    [InlineData("writer", false)]
    [InlineData("home:writer", true)]
    public void What_a_removed_space_agent_leaves_pointing_nowhere_depends_on_who_else_has_its_name(string namesake, bool dangles)
    {
        Create(TeamKind.Space, "billing", new(Description: "d"));
        Create(TeamKind.Space, "home", new(Description: "d"));
        Create(TeamKind.Agent, namesake, new(Description: "d"));
        Create(TeamKind.Agent, "billing:writer", new(Description: "d"));
        Edit(TeamKind.Space, "billing", new(Lead: "writer"));

        var said = _editor.Make(editor => editor.Remove(TeamKind.Agent, "billing:writer"));

        Assert.Equal(dangles, said.Contains("lead in spaces/billing/SPACE.md still names it."));
    }

    [Fact]
    public void A_reference_that_cannot_be_changed_safely_is_left_for_the_user()
    {
        Create(TeamKind.Agent, "writer", new(Description: "d"));
        var file = WriteFile(
            Path.Combine(Paths.AgentsDirectory, "planner", "AGENT.md"),
            $"---\n{Id}\nname: planner\ndescription: d\n\"delegates_to\": [writer]\n---\n");
        var before = File.ReadAllText(file);

        var said = _editor.Make(editor => editor.Edit(TeamKind.Agent, "writer", new(Name: "scribe")));

        Assert.Equal("Renamed the agent writer to scribe.\nChange delegates_to in agents/planner/AGENT.md by hand.", said);
        Assert.Equal(before, File.ReadAllText(file));
    }

    [Fact]
    public void Two_removed_at_the_same_moment_under_one_name_are_both_kept()
    {
        var editor = new TeamEditor(Paths, [], new Stopped(), _store.Changes);
        foreach (var description in new[] { "first", "second" })
        {
            editor.Make(made => made.Create(TeamKind.Agent, "writer", new(Description: description)));
            editor.Make(made => made.Remove(TeamKind.Agent, "writer"));
        }

        var removed = Directory.GetDirectories(Path.Combine(Paths.Home, "removed")).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(2, removed.Length);
        Assert.Contains("second", File.ReadAllText(Path.Combine(removed[1], "AGENT.md")));
    }

    [Fact]
    public void The_question_about_a_change_shows_what_changes()
    {
        Create(TeamKind.Space, "billing", new(Description: "d"));
        Create(TeamKind.Agent, "billing:clerk", new(Description: "d"));

        var edit = _editor.Edit(TeamKind.Space, "billing", new(Lead: "clerk"));
        var rename = _editor.Edit(TeamKind.Agent, "billing:clerk", new(Name: "keeper"));

        Assert.StartsWith("Change spaces/billing/SPACE.md:\n", edit.Summary);
        Assert.Contains("\n+ lead: clerk\n", edit.Summary);
        Assert.StartsWith(
            "Rename the agent billing:clerk to billing:keeper: spaces/billing/agents/clerk becomes spaces/billing/agents/keeper.",
            rename.Summary);
    }

    [Fact]
    public void The_question_shows_the_whole_file_and_says_what_it_opens_up()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Paths.Home, "code")).FullName;
        var long_ = new string('x', 300);
        var instructions = string.Join('\n', Enumerable.Range(1, 40).Select(line => $"line {line}"));

        var space = _editor.Create(TeamKind.Space, "billing", new(Description: long_, WorkingFolder: folder, Instructions: instructions));
        var agent = _editor.Create(TeamKind.Agent, "writer", new(Description: "d", DelegatesTo: ["enkidu"]));

        Assert.Contains(long_, space.Summary);
        Assert.Contains("+ line 40", space.Summary);
        Assert.EndsWith($"\nChats of this space can read everything in {folder} without asking.", space.Summary);
        Assert.EndsWith("\nIt has every tool, as far as your policy allows.\nIt may hand work to: enkidu.", agent.Summary);
        // Asking changes nothing.
        Assert.False(Directory.Exists(Paths.SpacesDirectory));
    }

    [Theory]
    [InlineData("""{"tools":["read_file","shell"]}""", "It gains these tools: shell.")]
    [InlineData("""{"unset":["tools"]}""", "It has every tool, as far as your policy allows.")]
    [InlineData("""{"tools":[]}""", null)]
    public void A_change_of_tools_is_pointed_out_only_when_it_adds_some(string change, string? note)
    {
        Create(TeamKind.Agent, "writer", new(Description: "d", Tools: ["read_file"]));

        var plan = _editor.Edit(
            TeamKind.Agent, "writer", System.Text.Json.JsonSerializer.Deserialize(change, ContractsJsonContext.Default.DefinitionChange)!);

        var last = plan.Summary.Split('\n')[^1];
        Assert.Equal(note, last.StartsWith("It ", StringComparison.Ordinal) ? last : null);
    }

    private sealed class Stopped : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
    }

    private void Create(TeamKind kind, string name, DefinitionChange change) => _editor.Make(editor => editor.Create(kind, name, change));

    private void Edit(TeamKind kind, string name, DefinitionChange change) => _editor.Make(editor => editor.Edit(kind, name, change));

    private AgentDefinition Agent(string name) => AgentLibrary.ScanAll(Paths).Agents.Single(agent => agent.QualifiedName == name);

    private SpaceDefinition Space(string name) => SpaceLibrary.Scan(Paths).Spaces.Single(space => space.Name == name);

    private static string WriteFile(string file, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
        return file;
    }

    private string Everything() => string.Join(
        '\n',
        Directory.EnumerateFileSystemEntries(Paths.Home, "*", SearchOption.AllDirectories)
            .Where(entry => !entry.StartsWith(Paths.StateDirectory, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(entry => File.Exists(entry) ? $"{entry}: {File.ReadAllText(entry)}" : entry));
}
