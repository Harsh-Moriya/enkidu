using Enkidu.Contracts;
using Enkidu.Core.Agents;
using Enkidu.Core.Conversations;
using Enkidu.Core.Spaces;

namespace Enkidu.Core.Tests;

public sealed class SystemPromptTests : IDisposable
{
    private readonly TemporaryHome _home = new();

    public void Dispose() => _home.Dispose();

    [Fact]
    public void The_users_files_are_given_as_they_are_now_and_missing_or_blank_ones_are_left_out()
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.UserFile, " \n\n");

        var bare = Build(folder: null);
        File.WriteAllText(_home.Paths.InstructionsFile, "Answer in French.\n");
        File.WriteAllText(_home.Paths.UserFile, "Lives in Pune.\n");
        var filled = Build("/projects/site");

        Assert.StartsWith("You are Enkidu,", bare);
        Assert.Contains("This conversation has no working folder.", bare);
        Assert.Contains("The working folder is /projects/site, and a relative path starts there.", filled);
        Assert.DoesNotContain(".md", bare);
        Assert.Contains(
            "\n\n# Instructions from ENKIDU.md\n\nAnswer in French."
            + "\n\n# About the user, from USER.md\n\nLives in Pune.\n\n# Where you are\n\n",
            filled);
        Assert.EndsWith("Today is 2026-03-04.", filled);
    }

    [Fact]
    public void The_model_is_told_how_approvals_work_so_that_it_can_say_how_to_be_asked_less()
    {
        var prompt = Build(folder: null);

        Assert.Contains("yes for the rest of the chat", prompt);
        Assert.Contains(Path.Combine("policies", "default.yaml").Replace('\\', '/'), prompt);
    }

    [Fact]
    public void With_the_web_app_on_the_model_is_told_where_it_is_and_to_send_the_user_there_before_a_file()
    {
        var off = Build(folder: null);
        var on = SystemPrompt.Build(_home.Paths, new FixedTime(), workingDirectory: null, webApp: "https://app.example.com");

        Assert.DoesNotContain("web app is on", off);
        Assert.DoesNotContain("More > Permissions", off);
        Assert.Contains("The user's web app is on, at https://app.example.com.", on);
        Assert.Contains("More > Permissions", on);
        Assert.Contains("before you tell them to edit a file or run a command", on);
    }

    [Fact]
    public void The_model_is_told_that_the_time_on_a_message_is_in_the_computers_own_zone()
    {
        Assert.Contains("in the time zone Enkidu keeps, which the line names, so there is no need to check either", Build(folder: null));
    }

    [Fact]
    public void The_model_is_told_what_it_is_and_to_read_its_guide_before_it_speaks_of_itself()
    {
        var prompt = SystemPrompt.Build(_home.Paths, new FixedTime(), workingDirectory: null, model: "openrouter:some/model");
        var review = SystemPrompt.Build(_home.Paths, new FixedTime(), workingDirectory: null, model: "openrouter:some/model", review: true);

        Assert.Contains($"You are Enkidu {ProductVersion.Current}, and the model answering is openrouter:some/model.", prompt);
        Assert.Contains("read the topic it concerns with about_enkidu", prompt);
        Assert.Contains("look with check_enkidu before you explain", prompt);
        Assert.Contains("Tasks, Handing work over, ", prompt);
        Assert.Contains("do not change your own program, settings, policy or secrets", prompt);
        // The review is not given the guide, so it is not told of it.
        Assert.DoesNotContain("about_enkidu", review);
    }

    [Fact]
    public void An_agents_instructions_follow_the_users_and_come_before_where_the_conversation_is()
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.UserFile, "Lives in Pune.\n");
        var writer = new AgentDefinition(Guid.CreateVersion7(), "writer", "Writes.", null, null, null, "Be brief.");
        var silent = writer with { Body = "" };

        var with = SystemPrompt.Build(_home.Paths, new FixedTime(), workingDirectory: null, writer);
        var without = SystemPrompt.Build(_home.Paths, new FixedTime(), workingDirectory: null, silent);

        Assert.Contains("Lives in Pune.\n\n# Your role as writer\n\nBe brief.\n\n# Where you are\n\n", with);
        Assert.DoesNotContain("Your role", without);
        Assert.Equal(without, Build(folder: null));
    }

    [Fact]
    public void An_agents_memory_follows_its_role_and_is_left_out_when_missing_or_blank_or_for_no_agent()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_home.Paths.AgentMemoryFile("writer"))!);
        var writer = new AgentDefinition(Guid.CreateVersion7(), "writer", "Writes.", null, null, null, "Be brief.");

        var missing = SystemPrompt.Build(_home.Paths, new FixedTime(), workingDirectory: null, writer);
        File.WriteAllText(_home.Paths.AgentMemoryFile("writer"), " \n");
        var blank = SystemPrompt.Build(_home.Paths, new FixedTime(), workingDirectory: null, writer);
        File.WriteAllText(_home.Paths.AgentMemoryFile("writer"), "- Answers in French\n");
        var filled = SystemPrompt.Build(_home.Paths, new FixedTime(), workingDirectory: null, writer);
        var noAgent = SystemPrompt.Build(_home.Paths, new FixedTime(), workingDirectory: null);

        Assert.DoesNotContain("MEMORY.md", missing);
        Assert.Equal(missing, blank);
        Assert.Contains(
            "# Your role as writer\n\nBe brief.\n\n# What you have learned as writer, from MEMORY.md\n\n- Answers in French\n\n# Where you are",
            filled);
        Assert.DoesNotContain("MEMORY.md", noAgent);
    }

    [Fact]
    public void A_spaces_skills_instructions_and_memory_are_added_ahead_of_the_agents_own()
    {
        var skill = Path.Combine(_home.Paths.SkillsDirectoryOf("work"), "oncall");
        Directory.CreateDirectory(skill);
        File.WriteAllText(Path.Combine(skill, "SKILL.md"), "---\nname: oncall\ndescription: Reads the notes.\n---\nRead them.");
        File.WriteAllText(_home.Paths.UserFile, "Lives in Pune.\n");
        File.WriteAllText(_home.Paths.SpaceMemoryFile("work"), "- Deploys on Fridays\n");
        var reviewer = new AgentDefinition(Guid.CreateVersion7(), "reviewer", "Reviews.", null, null, null, "Be strict.", "work");
        Directory.CreateDirectory(Path.GetDirectoryName(_home.Paths.AgentMemoryFile("reviewer", "work"))!);
        File.WriteAllText(_home.Paths.AgentMemoryFile("reviewer", "work"), "- Checks the tests\n");
        var space = new SpaceDefinition(Guid.CreateVersion7(), "work", "The billing service.", null, null, "Run the tests.");

        var inside = SystemPrompt.Build(_home.Paths, new FixedTime(), workingDirectory: null, reviewer, space);
        var bare = SystemPrompt.Build(_home.Paths, new FixedTime(), workingDirectory: null, reviewer, space with { Name = "other", Body = "" });
        var outside = Build(folder: null);

        Assert.Contains("- oncall: Reads the notes.", inside);
        Assert.Contains(
            "Lives in Pune.\n\n# The space work\n\nThis conversation is in the space work: The billing service.\n\nRun the tests."
            + "\n\n# What is known about the space work, from its MEMORY.md\n\n- Deploys on Fridays"
            + "\n\n# Your role as reviewer\n\nBe strict."
            + "\n\n# What you have learned as reviewer, from MEMORY.md\n\n- Checks the tests\n\n# Where you are",
            inside);
        Assert.Contains("This conversation is in the space other: The billing service.\n\n# Your role", bare);
        Assert.DoesNotContain("oncall", outside);
        Assert.DoesNotContain("# The space", outside);
    }

    [Fact]
    public void What_changes_from_day_to_day_comes_last_and_the_rest_is_the_same_bytes_each_time_so_a_provider_can_cache_it()
    {
        foreach (var name in new[] { "zeta", "alpha" })
        {
            var skill = Path.Combine(_home.Paths.SkillsDirectoryOf(null), name);
            Directory.CreateDirectory(skill);
            File.WriteAllText(Path.Combine(skill, "SKILL.md"), $"---\nname: {name}\ndescription: Does {name}.\n---\nBody.");
        }

        File.WriteAllText(_home.Paths.InstructionsFile, "Answer in French.\n");
        File.WriteAllText(_home.Paths.UserFile, "Lives in Pune.\n");
        Directory.CreateDirectory(Path.GetDirectoryName(_home.Paths.SpaceMemoryFile("work"))!);
        File.WriteAllText(_home.Paths.SpaceMemoryFile("work"), "- Deploys on Fridays\n");
        var reviewer = new AgentDefinition(Guid.CreateVersion7(), "reviewer", "Reviews.", null, null, null, "Be strict.", "work");
        Directory.CreateDirectory(Path.GetDirectoryName(_home.Paths.AgentMemoryFile("reviewer", "work"))!);
        File.WriteAllText(_home.Paths.AgentMemoryFile("reviewer", "work"), "- Checks the tests\n");
        var space = new SpaceDefinition(Guid.CreateVersion7(), "work", "The billing service.", null, null, "Run the tests.");

        string On(int day) => SystemPrompt.Build(_home.Paths, new FixedTime(day), "/projects/site", reviewer, space);
        var monday = On(4);
        var tuesday = On(5);

        Assert.Equal(monday, On(4));
        var cut = monday.IndexOf("Today is ", StringComparison.Ordinal);
        Assert.Equal(monday[..cut], tuesday[..cut]);
        Assert.Equal("Today is 2026-03-04.", monday[cut..]);
        Assert.Equal("Today is 2026-03-05.", tuesday[cut..]);
        int[] at =
        [
            monday.IndexOf("# Skills", StringComparison.Ordinal),
            monday.IndexOf("- alpha:", StringComparison.Ordinal),
            monday.IndexOf("- zeta:", StringComparison.Ordinal),
            monday.IndexOf("# Instructions from ENKIDU.md", StringComparison.Ordinal),
            monday.IndexOf("# About the user", StringComparison.Ordinal),
            monday.IndexOf("# The space work", StringComparison.Ordinal),
            monday.IndexOf("# Your role as reviewer", StringComparison.Ordinal),
            monday.IndexOf("# What you have learned as reviewer", StringComparison.Ordinal),
            monday.IndexOf("# Where you are", StringComparison.Ordinal),
        ];
        Assert.Equal(at.Order(), at);
        Assert.All(at, position => Assert.True(position > 0));
    }

    [Fact]
    public void What_the_model_is_told_of_the_sandbox_follows_the_working_folder()
    {
        var prompt = SystemPrompt.Build(_home.Paths, new FixedTime(), "/projects/site", sandbox: "Commands are confined.");

        Assert.EndsWith("a relative path starts there. Commands are confined. Today is 2026-03-04.", prompt);
        Assert.EndsWith("a relative path starts there. Today is 2026-03-04.", Build("/projects/site"));
    }

    [Fact]
    public void Only_a_chat_with_a_person_is_told_to_suggest_and_a_file_of_headings_adds_nothing()
    {
        HomeBootstrap.Run(_home.Paths);

        var chat = SystemPrompt.Build(_home.Paths, new FixedTime(), null, interactive: true);
        var unattended = SystemPrompt.Build(_home.Paths, new FixedTime(), null);
        var subAgent = SystemPrompt.Build(_home.Paths, new FixedTime(), null, subAgent: true, interactive: false);

        Assert.Contains("# Learning\n\nYou can put a change in the user's list with suggest", chat);
        Assert.Contains("use memory, knowledge or manage, which ask them at once, and not suggest.", chat);
        Assert.DoesNotContain("LEARNING.md", chat);
        Assert.DoesNotContain("Already in the user's list", chat);
        Assert.DoesNotContain("# Learning", unattended);
        Assert.DoesNotContain("# Learning", subAgent);
        Assert.True(File.Exists(_home.Paths.LearningFile));
    }

    [Fact]
    public void The_users_guidance_in_learning_md_follows_the_rules_and_the_date_stays_last()
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.UserFile, "Lives in Pune.\n");
        File.WriteAllText(_home.Paths.LearningFile, "# What to learn\n\nNever suggest anything about my health.\n");

        var prompt = SystemPrompt.Build(_home.Paths, new FixedTime(), null, interactive: true);

        Assert.Contains(
            "from LEARNING.md, which comes before the rules above:\n\n# What to learn\n\nNever suggest anything about my health.", prompt);
        // The user's files come before the guidance on suggesting, and the date comes last.
        Assert.True(prompt.IndexOf("Lives in Pune.", StringComparison.Ordinal) < prompt.IndexOf("# Learning", StringComparison.Ordinal));
        Assert.EndsWith("Today is 2026-03-04.", prompt);
    }

    [Fact]
    public void A_review_is_told_what_to_leave_alone_but_not_the_rules_for_a_chat()
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.LearningFile, "# What to learn\n\nNever suggest anything about my health.\n");

        var review = SystemPrompt.Build(_home.Paths, new FixedTime(), null, review: true);
        var plain = SystemPrompt.Build(_home.Paths, new FixedTime(), null);

        Assert.Contains("# Learning\n\nNothing you suggest changes anything until the user approves it.", review);
        Assert.Contains("which comes before the rules of the task:\n\n# What to learn\n\nNever suggest anything about my health.", review);
        Assert.DoesNotContain("Suggest one when the user corrected", review);
        Assert.DoesNotContain("# Learning", plain);
    }

    private string Build(string? folder) => SystemPrompt.Build(_home.Paths, new FixedTime(), folder);

    private sealed class FixedTime(int day = 4) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 3, day, 12, 0, 0, TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
