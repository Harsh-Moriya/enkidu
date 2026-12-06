using Enkidu.Core.Agents;
using Enkidu.Core.Conversations;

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

    private string Build(string? folder) => SystemPrompt.Build(_home.Paths, new FixedTime(), folder);

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 3, 4, 12, 0, 0, TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
