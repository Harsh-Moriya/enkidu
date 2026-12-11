using Enkidu.Core.Agents;
using Enkidu.Core.Skills;
using Enkidu.Core.Spaces;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class SpaceLibraryTests : IDisposable
{
    private readonly TemporaryHome _home = new();

    public void Dispose() => _home.Dispose();

    [Fact]
    public void A_space_is_read_with_its_fields_and_given_an_id_that_it_keeps()
    {
        var folder = Path.GetTempPath();
        var file = Space("work", $"description: The billing\n  service.\nlead: reviewer\nworking_folder: {folder}\n", "Run the tests.");

        var first = Assert.Single(SpaceLibrary.Scan(_home.Paths).Spaces);
        var again = Assert.Single(SpaceLibrary.Scan(_home.Paths).Spaces);

        Assert.Equal(("work", "The billing service.", "reviewer", folder.Trim(), "Run the tests."), (first.Name, first.Description, first.Lead, first.WorkingFolder, first.Body));
        Assert.Equal(first.Id, again.Id);
        Assert.Contains($"id: {first.Id}", File.ReadAllText(file));
        Assert.Equal(first, SpaceLibrary.Find(_home.Paths, first.Id));
        Assert.Null(SpaceLibrary.Find(_home.Paths, Guid.CreateVersion7()));
        Assert.Null(SpaceLibrary.Find(_home.Paths, id: null));
    }

    [Theory]
    [InlineData("", null, null)]
    [InlineData("sandbox: required\nsandbox_network: true\n", SandboxMode.Required, true)]
    [InlineData("sandbox: off\nsandbox_network: false\n", SandboxMode.Off, false)]
    [InlineData("sandbox: auto\n", SandboxMode.Auto, null)]
    public void A_space_may_set_its_sandbox_and_network(string front, SandboxMode? mode, bool? network)
    {
        Space("work", $"description: Work.\n{front}");

        var space = Assert.Single(SpaceLibrary.Scan(_home.Paths).Spaces);

        Assert.Equal((mode, network), (space.Sandbox, space.SandboxNetwork));
    }

    [Fact]
    public void Spaces_that_share_an_id_are_both_left_out_and_reported()
    {
        var id = Guid.CreateVersion7();
        Space("first", $"id: {id}\ndescription: One.\n");
        Space("second", $"id: {id}\ndescription: Two.\n");
        Space("third", "description: Three.\n");

        var scan = SpaceLibrary.Scan(_home.Paths);

        Assert.Equal(["third"], scan.Spaces.Select(space => space.Name));
        Assert.Equal(["first", "second"], scan.Problems.Select(problem => problem.Folder));
        Assert.StartsWith("Its id is also in the SPACE.md of second, as when a folder is copied", scan.Problems[0].Reason);
    }

    [Theory]
    [InlineData("none", "description: x\n", "cannot be named none")]
    [InlineData("Work", "description: x\n", "lowercase letters")]
    [InlineData("work", "", "no description")]
    [InlineData("work", "description: x\nworking_folder: code/billing\n", "must be a full path")]
    [InlineData("work", "id: 7\ndescription: x\n", "not a GUID")]
    [InlineData("work", "description: [\n", "not valid YAML")]
    [InlineData("work", "description: x\nsandbox: maybe\n", "sandbox must be auto, required or off, not \"maybe\"")]
    [InlineData("work", "description: x\nsandbox_network: often\n", "not valid YAML")]
    public void A_file_that_cannot_be_used_is_left_out_with_the_reason(string name, string front, string reason)
    {
        Space(name, front);

        var scan = SpaceLibrary.Scan(_home.Paths);

        Assert.Empty(scan.Spaces);
        var problem = Assert.Single(scan.Problems);
        Assert.Equal(name, problem.Folder);
        Assert.Contains(reason, problem.Reason);
    }

    [Theory]
    [InlineData("Just instructions.", "must start with")]
    [InlineData("---\ndescription: x\n---\n", "no name")]
    [InlineData("---\nname: billing\ndescription: x\n---\n", "the same as the folder's")]
    public void A_file_must_begin_with_front_matter_that_names_its_folder(string text, string reason)
    {
        File.WriteAllText(Space("work", "description: x\n"), text);

        var scan = SpaceLibrary.Scan(_home.Paths);

        Assert.Empty(scan.Spaces);
        Assert.Contains(reason, Assert.Single(scan.Problems).Reason);
    }

    [Theory]
    [InlineData(1024, true)]
    [InlineData(1025, false)]
    public void A_description_has_a_longest_length(int length, bool usable)
    {
        Space("work", $"description: {new string('x', length)}\n");

        Assert.Equal(usable ? 1 : 0, SpaceLibrary.Scan(_home.Paths).Spaces.Count);
    }

    [Fact]
    public void Inside_a_space_its_skills_are_added_and_take_the_place_of_those_with_the_same_name()
    {
        Space("work", "description: x\n");
        Skill(space: null, "deploy", "Deploys anything.");
        Skill(space: null, "notes", "Takes notes.");
        Skill("work", "deploy", "Deploys billing.");
        Skill("work", "oncall", "Reads the on-call notes.");

        var outside = SkillLibrary.Scan(_home.Paths).Skills;
        var inside = SkillLibrary.Scan(_home.Paths, "work").Skills;

        Assert.Equal([("deploy", "Deploys anything.", null), ("notes", "Takes notes.", null)], outside.Select(skill => (skill.Name, skill.Description, skill.Space)));
        Assert.Equal(
            [("deploy", "Deploys billing.", "work"), ("notes", "Takes notes.", null), ("oncall", "Reads the on-call notes.", "work")],
            inside.Select(skill => (skill.Name, skill.Description, skill.Space)));
    }

    [Fact]
    public void Inside_a_space_its_agents_are_added_and_take_the_place_of_those_with_the_same_name()
    {
        Space("work", "description: x\n");
        Space("home", "description: x\n");
        Agent(space: null, "writer", "Writes.");
        Agent("work", "writer", "Writes about billing.");
        Agent("work", "reviewer", "Reviews.");
        Agent("home", "cook", "Cooks.");

        var outside = AgentLibrary.Scan(_home.Paths).Agents;
        var inside = AgentLibrary.Scan(_home.Paths, "work").Agents;
        var all = AgentLibrary.ScanAll(_home.Paths).Agents;

        Assert.Equal(["enkidu", "writer"], outside.Select(agent => agent.QualifiedName));
        Assert.Equal(["enkidu", "work:reviewer", "work:writer"], inside.Select(agent => agent.QualifiedName));
        Assert.Equal(["enkidu", "writer", "home:cook", "work:reviewer", "work:writer"], all.Select(agent => agent.QualifiedName));
        Assert.Equal(5, all.Select(agent => agent.Id).Distinct().Count());
    }

    [Fact]
    public void A_chat_keeps_its_agent_only_where_that_agent_can_be()
    {
        Space("work", "description: x\n");
        Space("home", "description: x\n");
        Agent(space: null, "writer", "Writes.");
        Agent("work", "reviewer", "Reviews.");
        var all = AgentLibrary.ScanAll(_home.Paths).Agents;
        var writer = all.Single(agent => agent.QualifiedName == "writer").Id;
        var reviewer = all.Single(agent => agent.QualifiedName == "work:reviewer").Id;
        // Added after a chat with the writer that works everywhere had begun.
        Agent("work", "writer", "Writes about billing.");

        Assert.Equal("writer", AgentLibrary.Resolve(_home.Paths, writer, "work").QualifiedName);
        Assert.Equal("work:reviewer", AgentLibrary.Resolve(_home.Paths, reviewer, "work").QualifiedName);
        Assert.Equal("enkidu", AgentLibrary.Resolve(_home.Paths, reviewer, "home").QualifiedName);
        Assert.Equal("enkidu", AgentLibrary.Resolve(_home.Paths, reviewer).QualifiedName);
    }

    [Fact]
    public void A_space_cannot_replace_the_lead_agent_and_problems_in_a_space_are_told_apart()
    {
        Space("work", "description: x\n");
        Agent("work", "enkidu", "Leads.");
        Agent("work", "broken", description: null);
        Space("home", "description: x\n");
        Agent("home", "unfinished", description: null);
        var directory = Path.Combine(_home.Paths.SkillsDirectoryOf("work"), "bad");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "SKILL.md"), "no front matter");

        var inside = AgentLibrary.Scan(_home.Paths, "work");
        var outside = AgentLibrary.Scan(_home.Paths);

        Assert.Equal(["enkidu"], inside.Agents.Select(agent => agent.QualifiedName));
        Assert.Equal(["work:broken", "work:enkidu"], inside.Problems.Select(problem => problem.Folder).Order());
        Assert.Empty(outside.Problems);
        Assert.Equal("work:bad", Assert.Single(SkillLibrary.Scan(_home.Paths, "work").Problems).Folder);
        Assert.Empty(SkillLibrary.Scan(_home.Paths).Problems);
    }

    [Fact]
    public void Agents_in_a_folder_that_is_not_a_usable_space_are_not_offered()
    {
        Agent("loose", "helper", "Helps.");

        Assert.Equal(["enkidu"], AgentLibrary.ScanAll(_home.Paths).Agents.Select(agent => agent.QualifiedName));
    }

    private string Space(string name, string front, string body = "")
    {
        var directory = Path.Combine(_home.Paths.SpacesDirectory, name);
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, "SPACE.md");
        File.WriteAllText(file, $"---\nname: {name}\n{front}---\n{body}");
        return file;
    }

    private void Skill(string? space, string name, string description)
    {
        var directory = Path.Combine(_home.Paths.SkillsDirectoryOf(space), name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "SKILL.md"), $"---\nname: {name}\ndescription: {description}\n---\nDo it.");
    }

    private void Agent(string? space, string name, string? description)
    {
        var directory = Path.Combine(_home.Paths.AgentsDirectoryOf(space), name);
        Directory.CreateDirectory(directory);
        var line = description is null ? "" : $"description: {description}\n";
        File.WriteAllText(Path.Combine(directory, "AGENT.md"), $"---\nname: {name}\n{line}---\nWork.");
    }
}
