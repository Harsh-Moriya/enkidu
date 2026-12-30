using System.Text.Json;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class AboutToolTests
{
    [Fact]
    public void A_topic_is_a_heading_below_the_title_named_by_its_path_with_its_own_text()
    {
        var topics = AboutTool.Read(
            "# Title\nintro\n## Tasks\nabout tasks\n```\n# a comment\n## not one\n```\n### Timing\nabout timing\n#### Clock\nticks\n## API\n### Tasks\nroutes\n");

        Assert.Equal(["Title", "Tasks", "Tasks > Timing", "Tasks > Timing > Clock", "API", "API > Tasks"], topics.Select(topic => topic.Name));
        Assert.Equal("about tasks\n```\n# a comment\n## not one\n```", topics[1].Text);
        Assert.Equal("routes", topics[^1].Text);
    }

    [Theory]
    [InlineData("Tasks", "Tasks")]
    [InlineData(" tasks ", "Tasks")]
    [InlineData("api > tasks", "API > Tasks")]
    [InlineData("when a timed task runs", "Tasks > When a timed task runs")]
    public async Task A_topic_is_found_by_its_name_or_by_the_last_part_of_it_the_main_one_first(string asked, string found)
    {
        var said = await AskAsync(JsonSerializer.Serialize(new { topic = asked }));

        Assert.StartsWith($"# {found}\n\n", said);
    }

    [Fact]
    public async Task A_topic_names_what_is_under_it_and_no_topic_or_an_unknown_one_names_them_all()
    {
        var tools = await AskAsync("""{"topic":"Tools"}""");
        var all = await AskAsync("{}");
        var unknown = await Assert.ThrowsAsync<ToolException>(() => AskAsync("""{"topic":"Teleport"}"""));

        Assert.Contains("Under it: Tools > Approvals", tools);
        Assert.All([all, unknown.Message], list => Assert.Contains("Tasks, ", list));
        Assert.All([all, unknown.Message], list => Assert.Contains("Telegram", list));
        Assert.StartsWith("There is no topic Teleport.", unknown.Message);
    }

    [Fact]
    public async Task A_topic_comes_with_what_is_under_it_unless_that_is_long_when_the_parts_are_only_named()
    {
        // What happens to a reminder allowed late is under Tasks, which is what a model asks for.
        var tasks = await AskAsync("""{"topic":"Tasks"}""");
        var api = await AskAsync("""{"topic":"API"}""");

        Assert.Contains("\n\n# Tasks > When a timed task runs\n\n", tasks);
        Assert.Contains("Under it: API > Conversations", api);
        Assert.DoesNotContain("# API > Conversations", api);
    }

    // A model reads one topic before it answers, so each names the screen that does what the topic says to do by hand.
    [Theory]
    [InlineData("Time zone", "**More → Settings**")]
    [InlineData("Rules for a space or an agent", "**More → Permissions**")]
    [InlineData("Skills", "**More → Skills and tools**")]
    [InlineData("Password vault", "**More → Vault**")]
    [InlineData("Agents", "**More → Agents**")]
    [InlineData("Memory", "**More → Memory**")]
    [InlineData("Knowledge", "**More → Knowledge**")]
    [InlineData("Spaces", "**Spaces**")]
    [InlineData("Tasks", "**Tasks**")]
    [InlineData("Spending limits on runs", "**More → Settings**")]
    [InlineData("Provider keys", "**More → Models and providers**")]
    [InlineData("Choosing a model", "**More → Settings**")]
    [InlineData("Usage", "**More → Usage**")]
    [InlineData("Telegram", "**More → Telegram**")]
    [InlineData("Backup and restore", "**More → Server**")]
    public async Task A_topic_about_what_the_web_app_does_too_says_where_in_it(string topic, string screen)
    {
        var said = await AskAsync(JsonSerializer.Serialize(new { topic }));

        Assert.Contains("[web app](#web-app)", said);
        Assert.Contains(screen, said);
    }

    private static async Task<string> AskAsync(string arguments) =>
        (await AboutTool.Create().RunAsync(JsonElement.Parse(arguments), new ToolContext(null), TestContext.Current.CancellationToken)).Text;
}
