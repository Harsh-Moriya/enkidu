using Enkidu.Contracts;
using Enkidu.Core.Conversations;

namespace Enkidu.Core.Tests;

public sealed class HandOffStoreTests : IDisposable
{
    private readonly TemporaryStore _store = new();

    public void Dispose() => _store.Dispose();

    private ConversationStore Conversations => _store.Conversations;

    private ConversationLibrary Library => _store.Library;

    [Fact]
    public void Work_handed_over_is_a_linked_chat_whose_first_turn_knows_who_asked()
    {
        var (writer, space) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var root = Conversations.Create(spaceId: null).Id;
        var rootTurn = Conversations.PostMessage(root, "ask")!.TurnId;
        var (child, childTurn) = Conversations.HandOver(root, rootTurn, "call-1", space, "C:/work", writer, "Write it", "Write it down.");
        var (grandchild, _) = Conversations.HandOver(child, childTurn, "call-1", space, null, null, "Check it", "Check it.");

        var queued = Conversations.NextQueuedTurn(grandchild)!;
        var summary = Library.Summary(child)!;

        Assert.Equal(new HandedBy(child, childTurn, writer, space, new HandedBy(root, rootTurn, null, null)), queued.By);
        Assert.Null(Conversations.NextQueuedTurn(root)!.By);
        Assert.Equal(
            (ConversationKinds.HandOff, root, "Write it", writer, space, "C:/work"),
            (summary.Kind, summary.ParentId, summary.Title, summary.AgentId, summary.SpaceId, summary.WorkingDirectory));
        Assert.Equal("Write it down.", summary.Preview);
        Assert.Equal(ConversationKinds.Chat, Library.Summary(root)!.Kind);
        Assert.Equal(2, Conversations.HandOffsFrom(rootTurn));
        Assert.Equal(1, Conversations.HandOffsFrom(childTurn));
    }

    [Fact]
    public void A_message_sent_to_the_linked_chat_afterwards_was_asked_by_a_person()
    {
        var root = Conversations.Create(spaceId: null).Id;
        var rootTurn = Conversations.PostMessage(root, "ask")!.TurnId;
        var (child, first) = Conversations.HandOver(root, rootTurn, "call-1", null, null, null, null, "Do it.");
        Conversations.CancelQueuedTurn(child, first);
        Conversations.PostMessage(child, "and this");

        Assert.Null(Conversations.NextQueuedTurn(child)!.By);
    }

    [Fact]
    public void A_restart_ends_work_handed_over_that_had_not_started_and_keeps_other_waiting_turns()
    {
        var root = Conversations.Create(spaceId: null).Id;
        var rootTurn = Conversations.PostMessage(root, "ask")!.TurnId;
        Conversations.StartTurn(root, rootTurn, "test:default");
        var (child, childTurn) = Conversations.HandOver(root, rootTurn, "call-1", null, null, null, null, "Do it.");
        var other = Conversations.Create(spaceId: null).Id;
        var waiting = Conversations.PostMessage(other, "later")!.TurnId;

        Conversations.InterruptRunningTurns();

        Assert.Equal(TurnStatuses.Interrupted, Conversations.Outcome(child, childTurn).Status);
        Assert.Equal(TurnStatuses.Interrupted, Conversations.Outcome(root, rootTurn).Status);
        Assert.Equal(TurnStatuses.Queued, Conversations.Outcome(other, waiting).Status);
    }

    [Fact]
    public void Archiving_and_deleting_a_chat_take_the_chats_it_handed_work_to_with_it()
    {
        var root = Conversations.Create(spaceId: null).Id;
        var rootTurn = Conversations.PostMessage(root, "ask")!.TurnId;
        var (child, childTurn) = Conversations.HandOver(root, rootTurn, "call-1", null, null, null, null, "Do it.");
        var (grandchild, grandchildTurn) = Conversations.HandOver(child, childTurn, "call-1", null, null, null, null, "Check it.");
        Conversations.CancelQueuedTurn(root, rootTurn);
        Conversations.CancelQueuedTurn(child, childTurn);

        Library.Update(root, title: null, archived: true);
        var archived = Library.List(ArchiveFilters.Only, null, 10).Select(chat => chat.Id).Order();
        var whileOneWaits = Library.Delete(root);
        Conversations.CancelQueuedTurn(grandchild, grandchildTurn);
        var afterwards = Library.Delete(root);

        Assert.Equal(new[] { root, child, grandchild }.Order(), archived);
        Assert.Equal(DeleteOutcome.Busy, whileOneWaits);
        Assert.Equal(DeleteOutcome.Deleted, afterwards);
        Assert.False(Conversations.Exists(child));
        Assert.False(Conversations.Exists(grandchild));
    }
}
