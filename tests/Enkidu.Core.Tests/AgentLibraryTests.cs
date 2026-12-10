using Enkidu.Core.Agents;

namespace Enkidu.Core.Tests;

public sealed class AgentLibraryTests : IDisposable
{
    private readonly TemporaryHome _home = new();

    public void Dispose() => _home.Dispose();

    [Fact]
    public void Without_a_lead_agents_file_the_lead_agent_is_built_in_and_listed_first()
    {
        Agent("writer", "---\nname: writer\ndescription: Writes.\n---\nBe brief.");

        var scan = AgentLibrary.Scan(_home.Paths);

        Assert.Equal(["enkidu", "writer"], scan.Agents.Select(agent => agent.Name));
        Assert.Equal(Guid.Empty, scan.Agents[0].Id);
        Assert.True(scan.Agents[0].IsOrchestrator);
        Assert.Null(scan.Agents[0].Tools);
    }

    [Fact]
    public void An_agent_is_read_with_its_settings_and_instructions_and_other_fields_are_ignored()
    {
        Agent(
            "researcher",
            "---\nname: researcher\ndescription: >\n  Finds\n  sources.\nmodel: openrouter:some/model\nreasoning: high\ntools: [read_file, web_fetch]\ncolor: blue\n---\n\nCite everything.\r\nTwice.\n");

        var agent = Assert.Single(AgentLibrary.Scan(_home.Paths).Agents, listed => listed.Name == "researcher");

        Assert.Equal(
            ("Finds sources.", "openrouter:some/model", "high", "Cite everything.\nTwice."),
            (agent.Description, agent.Model, agent.Reasoning, agent.Body));
        Assert.Equal(["read_file", "web_fetch"], agent.Tools);
    }

    [Fact]
    public void An_empty_tools_list_is_kept_apart_from_a_missing_one()
    {
        Agent("quiet", "---\nname: quiet\ndescription: Says little.\ntools: []\n---\n");
        Agent("open", "---\nname: open\ndescription: Does anything.\n---\n");

        var agents = AgentLibrary.Scan(_home.Paths).Agents;

        Assert.Empty(agents.Single(agent => agent.Name == "quiet").Tools!);
        Assert.Null(agents.Single(agent => agent.Name == "open").Tools);
        Assert.Equal("", agents.Single(agent => agent.Name == "open").Body);
    }

    [Fact]
    public void A_file_of_the_lead_agent_replaces_the_built_in_one()
    {
        Agent("enkidu", "---\nname: enkidu\ndescription: Lead.\ntools: [read_file]\n---\nBe formal.");

        var lead = AgentLibrary.Scan(_home.Paths).Agents[0];

        Assert.Equal(("Lead.", "Be formal."), (lead.Description, lead.Body));
        Assert.NotEqual(Guid.Empty, lead.Id);
    }

    [Fact]
    public void An_id_is_added_to_a_file_without_one_and_the_rest_of_the_file_is_left_as_written()
    {
        var file = Agent("writer", "---\r\nname: writer\r\ndescription: Writes.\r\n---\r\nBe brief.\r\n");

        var first = AgentLibrary.Scan(_home.Paths).Agents.Single(agent => agent.Name == "writer");
        var second = AgentLibrary.Scan(_home.Paths).Agents.Single(agent => agent.Name == "writer");

        Assert.NotEqual(Guid.Empty, first.Id);
        Assert.Equal(first.Id, second.Id);
        Assert.Equal($"---\r\nid: {first.Id}\r\nname: writer\r\ndescription: Writes.\r\n---\r\nBe brief.\r\n", File.ReadAllText(file));
    }

    [Theory]
    [InlineData("id:\n")]
    [InlineData("id: \"\"\n")]
    [InlineData("id: # to come\n")]
    public void A_blank_id_line_is_filled_in_and_not_written_twice(string blank)
    {
        var file = Agent("writer", $"---\n{blank}name: writer\ndescription: Writes.\n---\nBe brief.");

        var agent = AgentLibrary.Scan(_home.Paths).Agents.Single(listed => listed.Name == "writer");

        Assert.Equal($"---\nid: {agent.Id}\nname: writer\ndescription: Writes.\n---\nBe brief.", File.ReadAllText(file));
    }

    [Fact]
    public void A_line_of_the_instructions_that_looks_like_an_id_is_left_alone_when_the_front_matter_has_none()
    {
        var file = Agent("writer", "---\nname: writer\ndescription: Writes.\n---\nid:\nBe brief.");

        var agent = AgentLibrary.Scan(_home.Paths).Agents.Single(listed => listed.Name == "writer");

        Assert.Equal($"---\nid: {agent.Id}\nname: writer\ndescription: Writes.\n---\nid:\nBe brief.", File.ReadAllText(file));
    }

    [Fact]
    public void A_file_that_cannot_be_given_an_id_is_left_out_with_the_reason()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "A read-only file stops the write only for an ordinary user on Windows.");
        var file = Agent("writer", "---\nname: writer\ndescription: Writes.\n---\nBe brief.");
        File.SetAttributes(file, FileAttributes.ReadOnly);

        var scan = AgentLibrary.Scan(_home.Paths);
        File.SetAttributes(file, FileAttributes.Normal);

        Assert.Equal(["enkidu"], scan.Agents.Select(agent => agent.Name));
        var problem = Assert.Single(scan.Problems);
        Assert.Equal("writer", problem.Folder);
        Assert.Contains("could not be read or given an id", problem.Reason);
    }

    [Theory]
    [InlineData(1024, true)]
    [InlineData(1025, false)]
    public void A_description_may_be_at_most_1024_characters(int length, bool usable)
    {
        Agent("writer", $"---\nname: writer\ndescription: {new string('d', length)}\n---\nBe brief.");

        var scan = AgentLibrary.Scan(_home.Paths);

        Assert.Equal(usable, scan.Agents.Any(agent => agent.Name == "writer"));
        Assert.Equal(usable, scan.Problems.Count == 0);
        Assert.All(scan.Problems, problem => Assert.Contains("longer than 1024 characters", problem.Reason));
    }

    [Fact]
    public void A_copied_folder_with_the_same_id_is_given_a_new_one_and_the_first_keeps_its_own()
    {
        var id = Guid.CreateVersion7();
        var original = Agent("a-writer", $"---\nid: {id}\nname: a-writer\ndescription: Writes.\n---\n");
        var copy = Agent("b-writer", $"---\nid: {id}\nname: b-writer\ndescription: Writes.\n---\n");

        var agents = AgentLibrary.Scan(_home.Paths).Agents;

        Assert.Equal(id, agents.Single(agent => agent.Name == "a-writer").Id);
        var changed = agents.Single(agent => agent.Name == "b-writer").Id;
        Assert.NotEqual(id, changed);
        Assert.Equal($"---\nid: {changed}\nname: b-writer\ndescription: Writes.\n---\n", File.ReadAllText(copy));
        Assert.Contains($"id: {id}", File.ReadAllText(original));
        // Read again, the copy keeps the id it was given.
        Assert.Equal(changed, AgentLibrary.Scan(_home.Paths).Agents.Single(agent => agent.Name == "b-writer").Id);
    }

    [Fact]
    public void An_id_that_is_not_a_guid_is_reported_and_never_overwritten()
    {
        var file = Agent("writer", "---\nid: not-an-id\nname: writer\ndescription: Writes.\n---\n");

        var scan = AgentLibrary.Scan(_home.Paths);

        Assert.DoesNotContain(scan.Agents, agent => agent.Name == "writer");
        Assert.Contains("is not a GUID", Assert.Single(scan.Problems).Reason);
        Assert.Contains("id: not-an-id", File.ReadAllText(file));
    }

    [Theory]
    [InlineData("just words", "must start with a --- block")]
    [InlineData("---\nname: [unclosed\n---\n", "not valid YAML")]
    [InlineData("---\ndescription: d\n---\n", "has no name")]
    [InlineData("---\nname: other\ndescription: d\n---\n", "The name \"other\" must be the same as the folder's, \"bad_Name\"")]
    [InlineData("---\nname: bad_Name\ndescription: d\n---\n", "lowercase letters, digits and single hyphens")]
    public void An_agent_that_cannot_be_used_is_left_out_with_the_reason_for_a_bad_name_or_front_matter(string content, string reason)
    {
        Agent("bad_Name", content);

        var scan = AgentLibrary.Scan(_home.Paths);

        Assert.Single(scan.Agents);
        var problem = Assert.Single(scan.Problems);
        Assert.Equal("bad_Name", problem.Folder);
        Assert.Contains(reason, problem.Reason);
    }

    [Theory]
    [InlineData("name: w\n", "has no description")]
    [InlineData("name: w\ndescription: d\nmodel: no-provider\n", "provider:model")]
    [InlineData("name: w\ndescription: d\nreasoning: loud\n", "reasoning must be one of off, low")]
    [InlineData("name: w\ndescription: d\ntools: [read_file, \" \"]\n", "empty name")]
    [InlineData("name: w\ndescription: d\ntools: read_file\n", "not valid YAML")]
    public void An_agent_whose_settings_are_wrong_is_left_out_with_the_reason(string front, string reason)
    {
        Agent("w", $"---\n{front}---\nBody");

        var scan = AgentLibrary.Scan(_home.Paths);

        Assert.Single(scan.Agents);
        Assert.Contains(reason, Assert.Single(scan.Problems).Reason);
    }

    [Fact]
    public void A_folder_without_an_agent_file_is_not_an_agent_and_is_left_alone()
    {
        Directory.CreateDirectory(Path.Combine(_home.Paths.AgentsDirectory, "empty"));
        File.WriteAllText(Path.Combine(_home.Paths.AgentsDirectory, "notes.md"), "not an agent");

        var scan = AgentLibrary.Scan(_home.Paths);

        Assert.Single(scan.Agents);
        Assert.Empty(scan.Problems);
    }

    [Fact]
    public void A_conversation_gets_its_agent_by_id_and_the_lead_agent_when_it_has_none_or_its_agent_is_gone()
    {
        Agent("writer", "---\nname: writer\ndescription: Writes.\n---\n");
        var writer = AgentLibrary.Scan(_home.Paths).Agents.Single(agent => agent.Name == "writer");

        Assert.Equal("writer", AgentLibrary.Resolve(_home.Paths, writer.Id).Name);
        Assert.Equal("enkidu", AgentLibrary.Resolve(_home.Paths, null).Name);
        Assert.Equal("enkidu", AgentLibrary.Resolve(_home.Paths, Guid.CreateVersion7()).Name);
    }

    [Fact]
    public void A_folder_renamed_by_hand_keeps_its_id_and_so_its_chats()
    {
        var file = Agent("writer", "---\nname: writer\ndescription: Writes.\n---\n");
        var before = AgentLibrary.Scan(_home.Paths).Agents.Single(agent => agent.Name == "writer").Id;
        var renamed = Path.Combine(_home.Paths.AgentsDirectory, "author");
        Directory.Move(Path.GetDirectoryName(file)!, renamed);
        File.WriteAllText(Path.Combine(renamed, "AGENT.md"), File.ReadAllText(Path.Combine(renamed, "AGENT.md")).Replace("name: writer", "name: author"));

        Assert.Equal("author", AgentLibrary.Resolve(_home.Paths, before).Name);
    }

    private string Agent(string folder, string content)
    {
        var directory = Path.Combine(_home.Paths.AgentsDirectory, folder);
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, AgentLibrary.FileName);
        File.WriteAllText(file, content);
        return file;
    }
}
