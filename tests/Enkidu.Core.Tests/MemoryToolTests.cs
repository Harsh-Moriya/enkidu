using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class MemoryToolTests : IDisposable
{
    private readonly TemporaryStore _home = new();
    private readonly List<ToolIntent> _asked = [];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _home.Dispose();

    [Fact]
    public async Task A_line_is_added_to_the_user_file_after_what_is_there_and_the_user_is_shown_the_change()
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.UserFile, "# About you\n\nLives in Pune.\n");

        var result = await RunAsync("""{"target":"user","action":"add","text":"Prefers metric units"}""");

        Assert.False(result.Failed, result.Output);
        Assert.Equal("# About you\n\nLives in Pune.\n- Prefers metric units\n", File.ReadAllText(_home.Paths.UserFile));
        var asked = Assert.Single(_asked);
        Assert.StartsWith("Add to what is known about the user, in USER.md:\n", asked.Summary);
        Assert.Contains("+ - Prefers metric units", asked.Summary);
        Assert.False(asked.MustAsk);
        Assert.Contains("Added to what is known about the user", result.Output);
    }

    // Another chat's prompt reads the file at any moment, this one's included.
    [Fact]
    public async Task A_line_is_added_while_the_file_is_being_read()
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.UserFile, "- Lives in Pune\n");
        using var reading = new FileStream(_home.Paths.UserFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        var result = await RunAsync("""{"target":"user","action":"add","text":"Prefers metric units"}""");

        Assert.False(result.Failed, result.Output);
        Assert.Equal("- Lives in Pune\n- Prefers metric units\n", File.ReadAllText(_home.Paths.UserFile));
    }

    [Fact]
    public async Task A_long_line_is_shown_whole_in_the_question()
    {
        var text = "Prefers " + new string('x', 300) + " and then this ending";

        await RunAsync($$"""{"target":"user","action":"add","text":"{{text}}"}""");

        Assert.Contains($"+ - {text}", Assert.Single(_asked).Summary);
    }

    [Fact]
    public async Task A_line_is_added_to_the_answering_agents_own_memory_and_its_folder_is_made()
    {
        var result = await RunAsync("""{"target":"agent","action":"add","text":"- Answers in French"}""", agent: "writer");

        Assert.False(result.Failed, result.Output);
        Assert.Equal("- Answers in French\n", File.ReadAllText(_home.Paths.AgentMemoryFile("writer")));
        Assert.Contains("the memory of the agent writer, in agents/writer/MEMORY.md", Assert.Single(_asked).Summary);
    }

    [Fact]
    public async Task Without_an_agent_the_memory_is_the_lead_agents()
    {
        await RunAsync("""{"target":"agent","action":"add","text":"Be brief"}""");

        Assert.Equal("- Be brief\n", File.ReadAllText(_home.Paths.AgentMemoryFile("enkidu")));
    }

    [Fact]
    public async Task A_line_is_replaced_and_another_removed_by_a_part_of_the_one_line_holding_it_and_the_rest_is_kept()
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.UserFile, "Mine, by hand.\n- Lives in Pune\n- Likes TEA\n- Uses Linux\n");

        var replaced = await RunAsync("""{"target":"user","action":"replace","match":"likes tea","text":"Likes coffee"}""");
        var removed = await RunAsync("""{"target":"user","action":"remove","match":"linux"}""");

        Assert.False(replaced.Failed, replaced.Output);
        Assert.False(removed.Failed, removed.Output);
        Assert.Equal("Mine, by hand.\n- Lives in Pune\n- Likes coffee\n", File.ReadAllText(_home.Paths.UserFile));
        Assert.Contains("- - Likes TEA", _asked[0].Summary);
        Assert.Contains("+ - Likes coffee", _asked[0].Summary);
        Assert.Contains("- - Uses Linux", _asked[1].Summary);
        Assert.StartsWith("Change what is known about the user, in USER.md:\n", _asked[0].Summary);
        Assert.StartsWith("Remove from what is known about the user, in USER.md:\n", _asked[1].Summary);
        Assert.StartsWith("Changed what is known about the user", replaced.Output);
        Assert.StartsWith("Removed from what is known about the user", removed.Output);
    }

    [Theory]
    [InlineData("""{"target":"user","action":"remove","match":"nothing like this"}""", "No line that starts with \"- \" holds \"nothing like this\"")]
    [InlineData("""{"target":"user","action":"remove","match":"Lives"}""", "2 lines hold \"Lives\"")]
    [InlineData("""{"target":"user","action":"remove","match":"by hand"}""", "No line that starts with \"- \" holds \"by hand\"")]
    [InlineData("""{"target":"user","action":"remove","match":"  "}""", "match must be part of one line")]
    [InlineData("""{"target":"user","action":"replace","match":"Pune","text":"a\nb"}""", "text must be one line")]
    [InlineData("""{"target":"user","action":"replace","match":"Pune"}""", "text is required")]
    [InlineData("""{"target":"user","action":"add","text":"Lives in Pune"}""", "already saved")]
    [InlineData("""{"target":"user","action":"add","text":"  "}""", "text must be one line")]
    [InlineData("""{"target":"team","action":"add","text":"x"}""", "target must be user, agent or space")]
    [InlineData("""{"target":"user","action":"wipe"}""", "action must be add, replace or remove")]
    [InlineData("""{"action":"add","text":"x"}""", "target is required")]
    public async Task A_call_that_does_not_name_one_line_or_one_change_is_refused_and_nothing_is_asked_or_written(string arguments, string reason)
    {
        Directory.CreateDirectory(_home.Paths.Home);
        const string Text = "Mine, by hand.\n- Lives in Pune\n- Lives near Pune\n";
        File.WriteAllText(_home.Paths.UserFile, Text);

        var result = await RunAsync(arguments);

        Assert.True(result.Failed);
        Assert.Contains(reason, result.Output);
        Assert.Empty(_asked);
        Assert.Equal(Text, File.ReadAllText(_home.Paths.UserFile));
    }

    [Fact]
    public async Task A_call_that_matches_nothing_or_too_much_lists_up_to_five_of_the_lines_there_are_to_choose_from()
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.UserFile, "Hand written.\n" + string.Concat(Enumerable.Range(1, 7).Select(i => $"- fact {i}\n")));

        var none = await RunAsync("""{"target":"user","action":"remove","match":"absent"}""");
        var several = await RunAsync("""{"target":"user","action":"remove","match":"fact"}""");

        Assert.Contains("Lines include:\n- fact 1\n- fact 2\n- fact 3\n- fact 4\n- fact 5", none.Output);
        Assert.DoesNotContain("fact 6", none.Output);
        Assert.DoesNotContain("Hand written", none.Output);
        Assert.Contains("7 lines hold \"fact\". Give part of exactly one line. Lines include:\n- fact 1", several.Output);
        Assert.DoesNotContain("fact 6", several.Output);
    }

    [Fact]
    public async Task A_file_with_no_lines_to_choose_from_says_nothing_of_any()
    {
        var result = await RunAsync("""{"target":"user","action":"remove","match":"x"}""");

        Assert.True(result.Failed);
        Assert.Equal("No line that starts with \"- \" holds \"x\". Give part of exactly one line.", result.Output);
    }

    [Fact]
    public async Task A_file_may_not_grow_past_its_cap_but_may_shrink_when_it_is_over()
    {
        Directory.CreateDirectory(_home.Paths.Home);
        var full = string.Concat(Enumerable.Range(0, 56).Select(i => $"- item{i:D2} {new string('.', 92)}\n"));
        File.WriteAllText(_home.Paths.UserFile, full);

        var fits = await RunAsync($$"""{"target":"user","action":"add","text":"{{new string('x', 90)}}"}""");
        var overflows = await RunAsync($$"""{"target":"user","action":"add","text":"{{new string('y', 200)}}"}""");
        File.WriteAllText(_home.Paths.UserFile, full + new string('z', 6000) + "\n");
        var shrinks = await RunAsync("""{"target":"user","action":"replace","match":"item00","text":"short"}""");
        var grows = await RunAsync("""{"target":"user","action":"add","text":"one more"}""");

        Assert.False(fits.Failed, fits.Output);
        Assert.True(overflows.Failed);
        Assert.Contains("may hold 6000. Replace or remove older lines first", overflows.Output);
        Assert.False(shrinks.Failed, shrinks.Output);
        Assert.True(grows.Failed);
    }

    [Fact]
    public async Task A_file_may_be_filled_to_exactly_its_cap_and_an_over_long_one_may_be_changed_without_growing()
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.UserFile, $"- {new string('a', 5000)}\n");

        var exact = await RunAsync($$"""{"target":"user","action":"add","text":"{{new string('b', 994)}}"}""");
        var exactLength = File.ReadAllText(_home.Paths.UserFile).Length;
        File.WriteAllText(_home.Paths.UserFile, $"- {new string('a', 6000)}\n- keep\n");
        var same = await RunAsync("""{"target":"user","action":"replace","match":"keep","text":"stay"}""");

        Assert.False(exact.Failed, exact.Output);
        Assert.Equal(6000, exactLength);
        Assert.False(same.Failed, same.Output);
    }

    [Fact]
    public async Task Removing_the_only_line_leaves_an_empty_file_and_a_new_file_has_no_byte_order_mark()
    {
        await RunAsync("""{"target":"agent","action":"add","text":"One"}""", agent: "writer");
        var bytes = File.ReadAllBytes(_home.Paths.AgentMemoryFile("writer"));

        await RunAsync("""{"target":"agent","action":"remove","match":"One"}""", agent: "writer");

        Assert.Equal("- One\n"u8.ToArray(), bytes);
        Assert.Equal("", File.ReadAllText(_home.Paths.AgentMemoryFile("writer")));
    }

    [Fact]
    public async Task A_file_that_uses_windows_line_endings_keeps_them()
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllBytes(_home.Paths.UserFile, "# About you\r\n- A\r\n"u8.ToArray());

        await RunAsync("""{"target":"user","action":"add","text":"B"}""");

        Assert.Equal("# About you\r\n- A\r\n- B\r\n", File.ReadAllText(_home.Paths.UserFile));
    }

    [Fact]
    public async Task Two_changes_at_once_both_land()
    {
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => RunAsync($$"""{"target":"agent","action":"add","text":"line {{i}}"}""", agent: "writer")));

        Assert.Equal(20, File.ReadAllLines(_home.Paths.AgentMemoryFile("writer")).Length);
    }

    [Fact]
    public async Task A_policy_that_denies_the_tool_stops_the_change()
    {
        var registry = Registry();

        var result = await registry.RunAsync(
            new ToolCall("1", "memory", """{"target":"user","action":"add","text":"x"}"""),
            new ToolContext(null),
            Guid.NewGuid(),
            (_, _) => Task.FromResult<string?>("The user said no."),
            Cancellation);

        Assert.True(result.Failed);
        Assert.DoesNotContain("- x", File.Exists(_home.Paths.UserFile) ? File.ReadAllText(_home.Paths.UserFile) : "");
        Assert.Empty(_home.Changes.List(null, null, 10));
    }

    [Fact]
    public async Task In_a_space_its_memory_can_be_saved_and_a_space_agents_memory_is_kept_in_the_space()
    {
        var here = new ToolContext(null, Agent: "reviewer", Space: "work", AgentSpace: "work");

        var space = await RunInAsync("""{"target":"space","action":"add","text":"Deploys on Fridays"}""", here);
        var agent = await RunInAsync("""{"target":"agent","action":"add","text":"Checks the tests"}""", here);

        Assert.False(space.Failed || agent.Failed);
        Assert.Equal("- Deploys on Fridays\n", File.ReadAllText(_home.Paths.SpaceMemoryFile("work")));
        Assert.Equal("- Checks the tests\n", File.ReadAllText(_home.Paths.AgentMemoryFile("reviewer", "work")));
        Assert.Contains("spaces/work/MEMORY.md", _asked[0].Summary);
        Assert.Contains("spaces/work/agents/reviewer/MEMORY.md", _asked[1].Summary);
        Assert.False(File.Exists(_home.Paths.AgentMemoryFile("reviewer")));
    }

    [Fact]
    public async Task Outside_a_space_there_is_no_space_memory_to_save_to()
    {
        var result = await RunInAsync("""{"target":"space","action":"add","text":"x"}""", new ToolContext(null));

        Assert.True(result.Failed);
        Assert.Contains("in no space", result.Output);
        Assert.Empty(_asked);
    }

    private ToolRegistry Registry() =>
        new([MemoryTool.Create(_home.Paths, _home.Changes)], new Secrets(_home.Paths, _ => null), _home.Paths.ToolOutputDirectory);

    private Task<ToolResult> RunAsync(string arguments, string? agent = null) =>
        RunInAsync(arguments, new ToolContext(null, Agent: agent));

    private Task<ToolResult> RunInAsync(string arguments, ToolContext context) =>
        Registry().RunAsync(
            new ToolCall("1", "memory", arguments),
            context,
            Guid.NewGuid(),
            (intent, _) =>
            {
                lock (_asked)
                {
                    _asked.Add(intent);
                }

                return Task.FromResult<string?>(null);
            },
            Cancellation);
}
