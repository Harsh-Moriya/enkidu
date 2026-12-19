using Enkidu.Core.Knowledge;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class KnowledgeToolTests : IDisposable
{
    private readonly TemporaryStore _home = new();
    private readonly List<ToolIntent> _asked = [];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _home.Dispose();

    [Fact]
    public async Task A_document_is_added_after_the_user_is_shown_the_whole_file_and_is_read_back_by_read_knowledge()
    {
        var result = await RunAsync("""{"action":"add","where":"global","path":"career/cv","description":"Work history.","text":"Ten years."}""");

        Assert.False(result.Failed, result.Output);
        var asked = Assert.Single(_asked);
        Assert.StartsWith("Add the document career/cv to the knowledge that works everywhere:\n@@ new file @@\n", asked.Summary);
        Assert.Contains("+ description: Work history.", asked.Summary);
        Assert.Contains("+ Ten years.", asked.Summary);
        Assert.False(asked.MustAsk);
        Assert.StartsWith("Added the document career/cv", result.Output);
        var read = await new ToolRegistry([ReadKnowledgeTool.Create(_home.Paths)], new Secrets(_home.Paths, _ => null), _home.Paths.ToolOutputDirectory)
            .RunAsync(new ToolCall("r", "read_knowledge", """{"path":"career/cv"}"""), new ToolContext(null), Guid.NewGuid(), (_, _) => Task.FromResult<string?>(null), Cancellation);
        Assert.EndsWith("Ten years.", read.Output);
    }

    [Fact]
    public async Task A_change_a_move_and_a_retirement_are_each_put_to_the_user_and_then_made()
    {
        Write("career/cv", "---\ndescription: d\n---\nOld.");

        var changed = await RunAsync("""{"action":"update","where":"global","path":"career/cv","text":"New."}""");
        var moved = await RunAsync("""{"action":"move","where":"global","path":"career/cv","to":"career/resume"}""");
        var retired = await RunAsync("""{"action":"retire","where":"global","path":"career/resume"}""");

        Assert.All([changed, moved, retired], result => Assert.False(result.Failed, result.Output));
        Assert.StartsWith("Change the document career/cv of the knowledge that works everywhere:", _asked[0].Summary);
        Assert.Equal("Move the document career/cv of the knowledge that works everywhere to career/resume.", _asked[1].Summary);
        Assert.StartsWith("Retire the document career/resume of the knowledge that works everywhere: it moves into knowledge/removed", _asked[2].Summary);
        Assert.Empty(KnowledgeLibrary.Scan(_home.Paths).Documents);
        Assert.Single(Directory.GetFiles(Path.Combine(_home.Paths.KnowledgeDirectory, "removed", "career")));
    }

    [Fact]
    public async Task Where_space_is_the_space_the_conversation_is_in_and_a_conversation_outside_one_is_told_so()
    {
        var inSpace = await RunAsync(
            """{"action":"add","where":"space","path":"targets","description":"Companies.","text":"Acme."}""", new ToolContext(null, Space: "hunt"));
        var outside = await RunAsync("""{"action":"add","where":"space","path":"targets","description":"Companies.","text":"Acme."}""");

        Assert.False(inSpace.Failed, inSpace.Output);
        Assert.Contains("to the knowledge of the space hunt", Assert.Single(_asked).Summary);
        Assert.True(File.Exists(Path.Combine(_home.Paths.SpacesDirectory, "hunt", "knowledge", "targets.md")));
        Assert.True(outside.Failed);
        Assert.Equal("This conversation is in no space. Use where global.", outside.Output);
    }

    [Theory]
    [InlineData("""{"action":"add","where":"global","path":"health/new","description":"d","text":"t"}""")]
    [InlineData("""{"action":"update","where":"global","path":"health/diet","text":"new"}""")]
    [InlineData("""{"action":"move","where":"global","path":"health/diet","to":"career/diet"}""")]
    [InlineData("""{"action":"move","where":"global","path":"career/cv","to":"health/cv"}""")]
    [InlineData("""{"action":"retire","where":"global","path":"health/diet"}""")]
    public async Task An_agent_limited_to_some_knowledge_cannot_write_beyond_it_by_any_action(string arguments)
    {
        Write("career/cv", "---\ndescription: d\n---\nCV.");
        Write("health/diet", "---\ndescription: d\n---\nDiet.");

        var result = await RunAsync(arguments, new ToolContext(null, Knowledge: ["career"]));

        Assert.True(result.Failed);
        Assert.Contains("may use only career", result.Output);
        Assert.Empty(_asked);
        Assert.Equal(["career/cv", "health/diet"], KnowledgeLibrary.Scan(_home.Paths).Documents.Select(document => document.Path));
        Assert.Equal("Diet.", KnowledgeLibrary.Scan(_home.Paths).Documents.Single(document => document.Path == "health/diet").Body);
    }

    [Theory]
    [InlineData("""{"action":"add","where":"global","path":"note","text":"t"}""", "description is required for add.")]
    [InlineData("""{"action":"add","where":"global","path":"note","description":"d"}""", "text is required for add.")]
    [InlineData("""{"action":"move","where":"global","path":"note"}""", "to is required for move.")]
    [InlineData("""{"action":"merge","where":"global","path":"note"}""", "action must be add, update, move or retire.")]
    [InlineData("""{"action":"retire","where":"nowhere","path":"note"}""", "where must be global or space.")]
    [InlineData("""{"action":"retire","where":"global"}""", "path is required: which document.")]
    [InlineData("""{"action":"add","where":"global","path":"Bad Name","description":"d","text":"t"}""", "A path is folders and a document")]
    [InlineData("""{"action":"retire","where":"global","path":"none"}""", "There is no document none in the knowledge that works everywhere.")]
    public async Task A_call_that_cannot_be_made_is_refused_with_what_is_wrong_and_nothing_is_asked(string arguments, string reason)
    {
        var result = await RunAsync(arguments);

        Assert.True(result.Failed);
        Assert.Contains(reason, result.Output);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task A_refusal_by_the_user_leaves_the_files_as_they_were()
    {
        var result = await RunAsync(
            """{"action":"add","where":"global","path":"note","description":"d","text":"t"}""", answer: "The user said no.");

        Assert.True(result.Failed);
        Assert.Equal("The user said no.", result.Output);
        Assert.False(Directory.Exists(_home.Paths.KnowledgeDirectory));
    }

    private void Write(string path, string content)
    {
        var file = Path.Combine(_home.Paths.KnowledgeDirectory, $"{path}.md");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }

    private Task<ToolResult> RunAsync(string arguments, ToolContext? context = null, string? answer = null) =>
        new ToolRegistry(
                [KnowledgeTool.Create(new KnowledgeEditor(_home.Paths, TimeProvider.System, _home.Changes))],
                new Secrets(_home.Paths, _ => null),
                _home.Paths.ToolOutputDirectory)
            .RunAsync(
                new ToolCall("call-1", "knowledge", arguments),
                context ?? new ToolContext(null),
                Guid.NewGuid(),
                (intent, _) =>
                {
                    _asked.Add(intent);
                    return Task.FromResult(answer);
                },
                Cancellation);
}
