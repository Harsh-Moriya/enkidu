using Enkidu.Core.Agents;
using Enkidu.Core.Conversations;
using Enkidu.Core.Spaces;

namespace Enkidu.Core.Tests;

public sealed class PolicyTests : IDisposable
{
    private readonly TemporaryHome _home = new();

    public PolicyTests() => HomeBootstrap.Run(_home.Paths);

    public void Dispose() => _home.Dispose();

    [Theory]
    [InlineData("read_file", ToolRule.Allow)]
    [InlineData("web_search", ToolRule.Allow)]
    [InlineData("create_image", ToolRule.Allow)]
    [InlineData("notify_user", ToolRule.Allow)]
    [InlineData("load_skill", ToolRule.Allow)]
    [InlineData("read_knowledge", ToolRule.Allow)]
    [InlineData("delegate", ToolRule.Allow)]
    [InlineData("use_server", ToolRule.Allow)]
    [InlineData("suggest", ToolRule.Allow)]
    [InlineData("read_chats", ToolRule.Allow)]
    [InlineData("about_enkidu", ToolRule.Allow)]
    [InlineData("check_enkidu", ToolRule.Allow)]
    [InlineData("github__create_issue", ToolRule.Ask)]
    [InlineData("memory", ToolRule.Ask)]
    [InlineData("knowledge", ToolRule.Ask)]
    [InlineData("write_file", ToolRule.Ask)]
    [InlineData("edit_file", ToolRule.Ask)]
    [InlineData("shell", ToolRule.Ask)]
    [InlineData("web_fetch", ToolRule.Ask)]
    [InlineData("send_mail", ToolRule.Ask)]
    public void A_new_home_allows_reading_and_searching_and_asks_about_everything_else(string tool, ToolRule expected) =>
        Assert.Equal(expected, Policy.RuleFor(_home.Paths, tool).Rule);

    [Theory]
    [InlineData("tools:\n  shell: ask\n", ToolRule.Allow)]
    [InlineData("tools:\n  suggest: deny\n", ToolRule.Deny)]
    public void A_policy_file_from_before_suggestions_lets_the_model_suggest_unless_the_file_says_otherwise(string content, ToolRule expected)
    {
        File.WriteAllText(_home.Paths.PolicyFile, content);

        Assert.Equal(expected, Policy.RuleFor(_home.Paths, "suggest").Rule);
    }

    [Theory]
    [InlineData("tools:\n  shell: ask\n", ToolRule.Allow)]
    [InlineData("tools:\n  read_chats: deny\n", ToolRule.Deny)]
    public void A_policy_file_from_before_reviews_lets_a_review_read_chats_unless_the_file_says_otherwise(string content, ToolRule expected)
    {
        File.WriteAllText(_home.Paths.PolicyFile, content);

        Assert.Equal(expected, Policy.RuleFor(_home.Paths, "read_chats").Rule);
    }

    [Theory]
    [InlineData("tools:\n  shell: ask\n", ToolRule.Allow)]
    [InlineData("tools:\n  gmail__send_message: ask\n", ToolRule.Ask)]
    [InlineData("tools:\n  gmail__send_message: deny\n", ToolRule.Deny)]
    public void A_tool_allowed_unless_listed_follows_the_file_that_lists_it(string content, ToolRule expected)
    {
        File.WriteAllText(_home.Paths.PolicyFile, content);

        Assert.Equal(expected, Policy.RuleFor(_home.Paths, "gmail__send_message", allowedUnlessListed: true).Rule);
    }

    [Fact]
    public void A_policy_file_from_before_servers_still_lets_the_model_load_one()
    {
        File.WriteAllText(_home.Paths.PolicyFile, "tools:\n  shell: ask\n");

        Assert.Equal(ToolRule.Allow, Policy.RuleFor(_home.Paths, "use_server").Rule);
        // Nor does such a file list the guide or the check, which change nothing.
        Assert.Equal(ToolRule.Allow, Policy.RuleFor(_home.Paths, "about_enkidu").Rule);
        Assert.Equal(ToolRule.Allow, Policy.RuleFor(_home.Paths, "check_enkidu").Rule);
        // And a message to the user's own phone was agreed to be allowed.
        Assert.Equal(ToolRule.Allow, Policy.RuleFor(_home.Paths, "notify_user").Rule);
    }

    [Theory]
    [InlineData("tools:\n  shell: ask\n", ToolRule.Allow)]
    [InlineData("tools:\n  read_knowledge: ask\n", ToolRule.Ask)]
    [InlineData("tools:\n  read_knowledge: deny\n", ToolRule.Deny)]
    public void Reading_knowledge_is_allowed_even_where_the_file_does_not_list_it_unless_the_file_says_otherwise(string content, ToolRule expected)
    {
        Write(content);

        Assert.Equal(expected, Policy.RuleFor(_home.Paths, "read_knowledge").Rule);
    }

    [Theory]
    [InlineData("tools:\n  shell: allow\n", ToolRule.Allow, ToolRule.Ask)]
    [InlineData("tools:\n  shell: deny\n", ToolRule.Deny, ToolRule.Ask)]
    [InlineData("# nothing\n", ToolRule.Ask, ToolRule.Ask)]
    [InlineData(null, ToolRule.Ask, ToolRule.Ask)]
    public void The_file_as_it_is_now_decides_and_what_it_does_not_say_is_asked(string? content, ToolRule shell, ToolRule read)
    {
        Write(content);

        Assert.Equal((shell, read), (Policy.RuleFor(_home.Paths, "shell").Rule, Policy.RuleFor(_home.Paths, "read_file").Rule));
    }

    [Theory]
    [InlineData("tools:\n  read_file: allow\n", ToolRule.Allow)]
    [InlineData("# nothing\n", ToolRule.Allow)]
    [InlineData("tools:\n  load_skill: ask\n", ToolRule.Ask)]
    [InlineData("tools:\n  load_skill: deny\n", ToolRule.Deny)]
    public void Loading_a_skill_is_allowed_even_where_the_file_does_not_list_it_unless_the_file_says_otherwise(string content, ToolRule expected)
    {
        Write(content);

        Assert.Equal(expected, Policy.RuleFor(_home.Paths, "load_skill").Rule);
    }

    [Theory]
    [InlineData("tools:\n  shell: yes\n", "tools.shell")]
    [InlineData("tools:\n  shell:\n", "tools.shell")]
    [InlineData("tools:\n  shell: Allow\n", "tools.shell")]
    [InlineData("tool:\n  shell: allow\n", "line 1")]
    [InlineData("tools:\n  shell: deny\n  shell: allow\n", "duplicate key shell")]
    public void A_mistake_in_the_file_is_reported_rather_than_guessed_at(string content, string where)
    {
        Write(content);

        var problem = Assert.Throws<InvalidDataException>(() => Policy.RuleFor(_home.Paths, "read_file"));

        Assert.Contains(where, problem.Message);
        Assert.Contains(_home.Paths.PolicyFile, problem.Message);
    }

    // What each file says about shell: the global one, the space's and the agent's. A null file does not list it.
    [Theory]
    [InlineData("ask", null, null, ToolRule.Ask, "policies/default.yaml")]
    [InlineData("ask", "allow", null, ToolRule.Allow, "spaces/work/policy.yaml")]
    [InlineData("ask", null, "allow", ToolRule.Allow, "spaces/work/agents/reviewer/policy.yaml")]
    [InlineData("ask", "allow", "ask", ToolRule.Ask, "spaces/work/agents/reviewer/policy.yaml")]
    [InlineData("allow", "deny", "allow", ToolRule.Deny, "spaces/work/policy.yaml")]
    [InlineData("allow", "ask", "deny", ToolRule.Deny, "spaces/work/agents/reviewer/policy.yaml")]
    [InlineData("deny", "allow", "allow", ToolRule.Deny, "policies/default.yaml")]
    public void A_space_and_an_agent_adjust_the_global_rule_the_stricter_of_them_winning_and_a_global_deny_is_final(
        string global, string? space, string? agent, ToolRule expected, string file)
    {
        Write($"tools:\n  shell: {global}\n");
        WriteLayer(_home.Paths.SpacePolicyFile("work"), space);
        WriteLayer(_home.Paths.AgentPolicyFile("reviewer", "work"), agent);

        Assert.Equal(new Ruling(expected, file), Policy.RuleFor(_home.Paths, "shell", Reviewer("work")));
    }

    [Fact]
    public void Only_the_files_of_the_turns_own_space_and_agent_are_read()
    {
        WriteLayer(_home.Paths.SpacePolicyFile("home"), "deny");
        WriteLayer(_home.Paths.AgentPolicyFile("writer"), "deny");
        WriteLayer(_home.Paths.AgentPolicyFile("reviewer"), "deny");

        Assert.Equal(ToolRule.Ask, Policy.RuleFor(_home.Paths, "shell", Reviewer("work")).Rule);
        Assert.Equal(ToolRule.Ask, Policy.RuleFor(_home.Paths, "shell").Rule);
    }

    [Fact]
    public void The_lead_agent_has_a_file_of_its_own_too()
    {
        WriteLayer(_home.Paths.AgentPolicyFile("enkidu"), "deny");

        Assert.Equal(new Ruling(ToolRule.Deny, "agents/enkidu/policy.yaml"), Policy.RuleFor(_home.Paths, "shell"));
    }

    [Theory]
    [InlineData("allow")]
    [InlineData("deny")]
    public void A_mistake_in_a_spaces_file_is_reported_even_where_the_global_file_decides(string global)
    {
        Write($"tools:\n  shell: {global}\n");
        WriteLayer(_home.Paths.SpacePolicyFile("work"), "never");

        var problem = Assert.Throws<InvalidDataException>(() => Policy.RuleFor(_home.Paths, "shell", Reviewer("work")));

        Assert.Contains(_home.Paths.SpacePolicyFile("work"), problem.Message);
    }

    [Theory]
    [InlineData("allow", null, ToolRule.Ask)]
    [InlineData("ask", "allow", ToolRule.Ask)]
    [InlineData("allow", "deny", ToolRule.Deny)]
    [InlineData("deny", null, ToolRule.Deny)]
    public void Nothing_runs_unasked_while_the_chats_space_or_agent_cannot_be_had(string global, string? agent, ToolRule expected)
    {
        Write($"tools:\n  shell: {global}\n");
        WriteLayer(_home.Paths.AgentPolicyFile("enkidu"), agent);
        var scope = new TurnScope(new AgentDefinition(Guid.Empty, "enkidu", "Leads.", null, null, null, ""), Incomplete: true);

        Assert.Equal(expected, Policy.RuleFor(_home.Paths, "shell", scope).Rule);
    }

    [Theory]
    [InlineData("ask", "allow", ToolRule.Ask, "agents/writer/policy.yaml")]
    [InlineData("allow", "ask", ToolRule.Ask, "spaces/work/agents/reviewer/policy.yaml")]
    [InlineData("allow", "allow", ToolRule.Allow, "spaces/work/agents/reviewer/policy.yaml")]
    [InlineData("deny", "allow", ToolRule.Deny, "agents/writer/policy.yaml")]
    public void Work_handed_over_gets_no_looser_rule_than_whoever_handed_it_over_had(
        string caller, string target, ToolRule expected, string file)
    {
        WriteLayer(_home.Paths.AgentPolicyFile("writer"), caller);
        WriteLayer(_home.Paths.AgentPolicyFile("reviewer", "work"), target);
        var writer = new TurnScope(new AgentDefinition(Guid.CreateVersion7(), "writer", "Writes.", null, null, null, ""));
        var handed = Reviewer("work") with { Caller = writer };

        Assert.Equal(new Ruling(expected, file), Policy.RuleFor(_home.Paths, "shell", handed));
    }

    [Fact]
    public void A_deny_far_up_the_chain_of_hand_offs_still_counts()
    {
        WriteLayer(_home.Paths.AgentPolicyFile("enkidu"), "deny");
        var lead = new TurnScope(new AgentDefinition(Guid.Empty, "enkidu", "Leads.", null, null, null, ""));
        var writer = new TurnScope(new AgentDefinition(Guid.CreateVersion7(), "writer", "Writes.", null, null, null, ""), Caller: lead);

        Assert.Equal(ToolRule.Deny, Policy.RuleFor(_home.Paths, "shell", Reviewer("work") with { Caller = writer }).Rule);
    }

    // A write in a run's own files folder: only what a space or an agent says for itself still asks.
    [Theory]
    [InlineData("ask", null, null, ToolRule.Allow)]
    [InlineData("ask", "ask", null, ToolRule.Ask)]
    [InlineData("ask", null, "ask", ToolRule.Ask)]
    [InlineData("ask", "allow", null, ToolRule.Allow)]
    [InlineData("ask", null, "deny", ToolRule.Deny)]
    [InlineData("deny", null, null, ToolRule.Deny)]
    public void A_write_in_a_runs_own_folder_is_not_asked_about_unless_the_space_or_agent_says_to(
        string global, string? space, string? agent, ToolRule expected)
    {
        Write($"tools:\n  shell: {global}\n");
        WriteLayer(_home.Paths.SpacePolicyFile("work"), space);
        WriteLayer(_home.Paths.AgentPolicyFile("reviewer", "work"), agent);

        Assert.Equal(expected, Policy.RuleFor(_home.Paths, "shell", Reviewer("work"), ownFiles: true).Rule);
    }

    [Fact]
    public void A_write_in_a_runs_own_folder_is_still_asked_about_where_the_caller_or_a_missing_file_says_so()
    {
        WriteLayer(_home.Paths.AgentPolicyFile("writer"), "ask");
        var writer = new TurnScope(new AgentDefinition(Guid.CreateVersion7(), "writer", "Writes.", null, null, null, ""));
        var other = new TurnScope(new AgentDefinition(Guid.CreateVersion7(), "planner", "Plans.", null, null, null, ""));
        var incomplete = other with { Incomplete = true };

        Assert.Equal(ToolRule.Ask, Policy.RuleFor(_home.Paths, "shell", Reviewer("work") with { Caller = writer }, ownFiles: true).Rule);
        Assert.Equal(ToolRule.Allow, Policy.RuleFor(_home.Paths, "shell", Reviewer("work") with { Caller = other }, ownFiles: true).Rule);
        Assert.Equal(ToolRule.Ask, Policy.RuleFor(_home.Paths, "shell", incomplete, ownFiles: true).Rule);
    }

    // A reviewer that belongs to the space, answering in it.
    private static TurnScope Reviewer(string space) => new(
        new AgentDefinition(Guid.CreateVersion7(), "reviewer", "Reviews.", null, null, null, "", space),
        new SpaceDefinition(Guid.CreateVersion7(), space, "Test space.", null, null, ""));

    private static void WriteLayer(string file, string? rule)
    {
        if (rule is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, $"tools:\n  shell: {rule}\n");
        }
    }

    private void Write(string? content)
    {
        if (content is null)
        {
            File.Delete(_home.Paths.PolicyFile);
        }
        else
        {
            File.WriteAllText(_home.Paths.PolicyFile, content);
        }
    }
}
