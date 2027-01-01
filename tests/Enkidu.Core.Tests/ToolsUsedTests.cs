using Enkidu.Contracts;

namespace Enkidu.Core.Tests;

public sealed class ToolsUsedTests : IDisposable
{
    private readonly TemporaryStore _store = new();

    public void Dispose() => _store.Dispose();

    // What an agent handed the work read is in what its chat was told, so it counts for the chat.
    [Fact]
    public void A_tool_that_answered_an_agent_the_work_was_handed_to_counts_for_the_whole_chat()
    {
        var conversations = _store.Conversations;
        var chat = conversations.Create(spaceId: null).Id;
        var other = conversations.Create(spaceId: null).Id;
        var turn = conversations.PostMessage(chat, "look")!.TurnId;
        var (handed, its) = conversations.HandOver(chat, turn, "1", spaceId: null, workingDirectory: null, agentId: null, title: null, "read the mail");
        var (further, theirs) = conversations.HandOver(handed, its, "2", spaceId: null, workingDirectory: null, agentId: null, title: null, "and on");

        conversations.CompleteTool(further, new ToolCompletedData(Guid.CreateVersion7(), theirs, "3", "gmail__search_threads", Failed: false, "a mail"));

        Assert.All([chat, handed, further], one => Assert.Equal(["gmail__search_threads"], conversations.ToolsUsedIn(one)));
        Assert.Empty(conversations.ToolsUsedIn(other));
    }
}
