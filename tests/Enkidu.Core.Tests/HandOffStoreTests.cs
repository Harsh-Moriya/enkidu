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
    public void The_chat_a_person_started_is_found_from_work_handed_on_however_far_down_it_is()
    {
        var root = Conversations.Create(spaceId: null).Id;
        var rootTurn = Conversations.PostMessage(root, "ask")!.TurnId;
        var (child, childTurn) = Conversations.HandOver(root, rootTurn, "call-1", null, null, null, null, "Do it.");
        var (grandchild, grandchildTurn) = Conversations.HandOver(child, childTurn, "call-1", null, null, null, null, "Do part.");

        Assert.Equal((root, root, root), (Conversations.RootOf(root, rootTurn), Conversations.RootOf(child, childTurn), Conversations.RootOf(grandchild, grandchildTurn)));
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
    public void A_question_in_handed_work_is_raised_on_the_chat_a_person_asked_in_and_answered_there_for_the_asker_only()
    {
        var (root, rootTurn, child, childTurn) = Handed();
        var (grandchild, grandchildTurn) = Conversations.HandOver(child, childTurn, "call-1", null, null, null, null, "Check it.");
        var asked = new ApprovalRequestedData(Guid.CreateVersion7(), grandchildTurn, "call-9", "shell", "Run it", "reviewer");
        var unrelated = Conversations.Create(spaceId: null).Id;

        Conversations.RequestApproval(grandchild, asked);
        var elsewhere = Conversations.AnswerApproval(unrelated, asked.ApprovalId, ApprovalAnswers.Yes);
        var answered = Conversations.AnswerApproval(root, asked.ApprovalId, ApprovalAnswers.YesForChat);

        Assert.Equal((ApprovalOutcome.Unknown, ApprovalOutcome.Recorded), (elsewhere, answered));
        Assert.Equal(
            asked with { TurnId = rootTurn, HandedTo = grandchild },
            Data<ApprovalRequestedData>(root, EventTypes.ApprovalRequested));
        Assert.Equal(asked, Data<ApprovalRequestedData>(grandchild, EventTypes.ApprovalRequested));
        Assert.Equal(rootTurn, Data<ApprovalResolvedData>(root, EventTypes.ApprovalResolved).TurnId);
        Assert.Equal(grandchildTurn, Data<ApprovalResolvedData>(grandchild, EventTypes.ApprovalResolved).TurnId);
        Assert.Empty(_store.EventsOf(child, EventTypes.ApprovalRequested));
        Assert.True(Conversations.HasGrant(grandchild, "shell"));
        Assert.False(Conversations.HasGrant(root, "shell"));
    }

    [Fact]
    public void A_question_lapses_on_both_chats_when_the_handed_work_ends()
    {
        var (root, _, child, childTurn) = Handed();
        var asked = new ApprovalRequestedData(Guid.CreateVersion7(), childTurn, "call-9", "shell", "Run it");
        Conversations.RequestApproval(child, asked);

        Conversations.AbandonTurn(child, childTurn, TurnStatuses.Interrupted);

        Assert.Equal(ApprovalStatuses.Expired, Data<ApprovalResolvedData>(root, EventTypes.ApprovalResolved).Status);
        Assert.Equal(ApprovalOutcome.AlreadyResolved, Conversations.AnswerApproval(root, asked.ApprovalId, ApprovalAnswers.Yes));
    }

    [Fact]
    public void A_tool_allowed_during_handed_work_is_asked_about_again_when_that_chat_is_used_later()
    {
        var (root, _, child, childTurn) = Handed();
        Allow(root, child, childTurn, "shell");
        var whileHanded = Conversations.HasGrant(child, "shell");

        Conversations.AbandonTurn(child, childTurn, TurnStatuses.Interrupted);
        var later = Conversations.PostMessage(child, "and again")!.TurnId;
        var afterwards = Conversations.HasGrant(child, "shell");
        // Allowed by the user in that chat itself, so it lasts as in any chat.
        Allow(child, child, later, "write_file");
        Conversations.AbandonTurn(child, later, TurnStatuses.Interrupted);

        Assert.Equal((true, false, true), (whileHanded, afterwards, Conversations.HasGrant(child, "write_file")));
    }

    private void Allow(Guid answeredOn, Guid asker, Guid turn, string tool)
    {
        var asked = new ApprovalRequestedData(Guid.CreateVersion7(), turn, "call-9", tool, "Run it");
        Conversations.RequestApproval(asker, asked);
        Assert.Equal(ApprovalOutcome.Recorded, Conversations.AnswerApproval(answeredOn, asked.ApprovalId, ApprovalAnswers.YesForChat));
    }

    private (Guid Root, Guid RootTurn, Guid Child, Guid ChildTurn) Handed()
    {
        var root = Conversations.Create(spaceId: null).Id;
        var rootTurn = Conversations.PostMessage(root, "ask")!.TurnId;
        var (child, childTurn) = Conversations.HandOver(root, rootTurn, "call-1", null, null, null, null, "Do it.");
        return (root, rootTurn, child, childTurn);
    }

    private T Data<T>(Guid conversationId, string type) => TemporaryStore.Data<T>(Assert.Single(_store.EventsOf(conversationId, type)));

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
        // A change that says nothing about archiving leaves the linked chats as they are.
        Library.Update(root, title: "Renamed", archived: null);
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
