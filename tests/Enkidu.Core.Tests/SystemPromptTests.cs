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

    private string Build(string? folder) => SystemPrompt.Build(_home.Paths, new FixedTime(), folder);

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 3, 4, 12, 0, 0, TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
