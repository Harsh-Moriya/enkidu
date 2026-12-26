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

    private static async Task<string> AskAsync(string arguments) =>
        (await AboutTool.Create().RunAsync(JsonElement.Parse(arguments), new ToolContext(null), TestContext.Current.CancellationToken)).Text;
}
