using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tests;

public sealed class ConversationLibraryTests : IDisposable
{
    private readonly TemporaryStore _store = new();

    public void Dispose() => _store.Dispose();

    private ConversationStore Conversations => _store.Conversations;

    private ConversationLibrary Library => _store.Library;

    [Fact]
    public async Task Only_chats_with_messages_are_listed_most_recently_active_first_with_the_start_of_what_was_asked()
    {
        var opened = Conversations.Create(spaceId: null).Id;
        var older = Said("older question");
        await Task.Delay(5, TestContext.Current.CancellationToken);
        var newer = Said(new string('q', 300));

        var listed = Library.List(ArchiveFilters.Exclude, query: null, limit: 10);

        Assert.Equal([newer, older], listed.Select(c => c.Id));
        Assert.DoesNotContain(listed, c => c.Id == opened);
        Assert.Equal(new string('q', 200), listed[0].Preview);
        Assert.Equal("older question", listed[1].Preview);
        Assert.All(listed, c => Assert.Null(c.Title));
    }

    [Fact]
    public void Archived_chats_are_listed_only_when_asked_for_and_the_limit_counts()
    {
        var kept = Said("kept");
        var archived = Said("archived");
        Said("another");
        Library.Update(archived, title: null, archived: true);

        Assert.DoesNotContain(Library.List(ArchiveFilters.Exclude, null, 10), c => c.Id == archived);
        Assert.Equal([archived], Library.List(ArchiveFilters.Only, null, 10).Select(c => c.Id));
        Assert.Equal(3, Library.List(ArchiveFilters.All, null, 10).Count);
        Assert.Single(Library.List(ArchiveFilters.All, null, 1));
        Assert.Contains(Library.List("unknown value", null, 10), c => c.Id == kept);
    }

    [Fact]
    public void A_search_finds_what_the_user_and_the_model_said_by_words_and_the_start_of_the_last_one()
    {
        var byUser = Said("How do I roast a pumpkin?");
        var byModel = Said("something", reply: "Use a hot oven for the squash.");
        Said("unrelated", reply: "nothing here");

        Assert.Equal([byUser], Ids("pumpkin"));
        Assert.Equal([byUser], Ids("PUMPKIN roast"));
        Assert.Equal([byUser], Ids("roast pump"));
        Assert.Equal([byModel], Ids("hot oven"));
        Assert.Empty(Ids("oven pumpkin"));
        Assert.Empty(Ids("zucchini"));
    }

    [Fact]
    public void A_search_ignores_case_and_accents_and_shows_the_passage_that_matched()
    {
        var chat = Said("A long preamble. The café on the corner serves excellent croissants every morning.");

        var found = Assert.Single(Library.List(ArchiveFilters.Exclude, "CAFE croissant", 10));

        Assert.Equal(chat, found.Id);
        Assert.Contains("croissants", found.Snippet);
    }

    [Fact]
    public void A_search_does_not_look_in_tool_output_and_a_listing_has_no_snippet()
    {
        var chat = Said("read the file");
        var turn = Conversations.PostMessage(chat, "again")!.TurnId;
        Conversations.StartTurn(chat, turn, "p:m");
        Conversations.CompleteTool(chat, new ToolCompletedData(Guid.CreateVersion7(), turn, "call", "read_file", false, "needle in the output"));

        Assert.Empty(Ids("needle"));
        Assert.Null(Library.List(ArchiveFilters.Exclude, null, 10)[0].Snippet);
    }

    [Theory]
    [InlineData("AND")]
    [InlineData("pump* OR")]
    [InlineData("pumpkin\" OR \"x")]
    [InlineData("col:umn NEAR(")]
    public void Words_with_the_search_syntax_in_them_are_looked_for_as_written(string query)
    {
        Said("pumpkin soup");

        // None of these is an error, and none finds more than the words say.
        var found = Library.List(ArchiveFilters.Exclude, query, 10);

        Assert.True(found.Count <= 1);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("-- ** \"\"")]
    [InlineData("\"")]
    public void A_query_without_a_word_is_refused(string query) =>
        Assert.Throws<ArgumentException>(() => Library.List(ArchiveFilters.Exclude, query, 10));

    [Fact]
    public void A_search_also_finds_a_chat_by_its_title_and_percent_signs_are_not_wildcards()
    {
        var chat = Said("nothing about it");
        Said("another");
        Library.Update(chat, "Tax 100% review_2026", archived: null);

        Assert.Equal([chat], Ids("100% review"));
        Assert.Equal([chat], Ids("review_2026"));
        Assert.Empty(Ids("1%0"));
        Assert.Empty(Ids("100_ review"));
    }

    [Fact]
    public void A_backslash_in_a_title_is_looked_for_as_written()
    {
        var chat = Said("nothing about it");
        Library.Update(chat, @"Notes in work\notes", archived: null);

        Assert.Equal([chat], Ids(@"work\notes"));
        Assert.Empty(Ids(@"work\\notes"));
    }

    [Fact]
    public void A_chats_model_and_reasoning_are_set_kept_and_reset_and_a_new_model_clears_the_level()
    {
        var chat = Said("hello");
        var before = Library.Summary(chat)!;
        Assert.Equal((null, null), (before.Model, before.Reasoning));

        var set = Library.Update(chat, title: null, archived: null, model: "p:one", reasoning: "high")!;
        Assert.Equal(("p:one", "high"), (set.Model, set.Reasoning));

        var level = Library.Update(chat, title: null, archived: null, reasoning: "low")!;
        Assert.Equal(("p:one", "low"), (level.Model, level.Reasoning));

        var renamed = Library.Update(chat, "Kept", archived: null)!;
        Assert.Equal(("p:one", "low"), (renamed.Model, renamed.Reasoning));

        var switched = Library.Update(chat, title: null, archived: null, model: "p:two")!;
        Assert.Equal(("p:two", null), (switched.Model, switched.Reasoning));

        var both = Library.Update(chat, title: null, archived: null, model: "p:three", reasoning: "medium")!;
        Assert.Equal(("p:three", "medium"), (both.Model, both.Reasoning));

        var unleveled = Library.Update(chat, title: null, archived: null, reasoning: "")!;
        Assert.Equal(("p:three", null), (unleveled.Model, unleveled.Reasoning));

        Library.Update(chat, title: null, archived: null, reasoning: "low");
        var reset = Library.Update(chat, title: null, archived: null, model: "")!;
        Assert.Equal((null, null), (reset.Model, reset.Reasoning));
        // Choosing a model is not activity, so the chat keeps its place in the list.
        Assert.Equal(before.UpdatedAt, reset.UpdatedAt);
    }

    [Fact]
    public void A_search_respects_the_archive_filter()
    {
        var chat = Said("pumpkin");
        Library.Update(chat, null, archived: true);

        Assert.Empty(Library.List(ArchiveFilters.Exclude, "pumpkin", 10));
        Assert.Single(Library.List(ArchiveFilters.Only, "pumpkin", 10));
    }

    [Fact]
    public void Renaming_and_archiving_change_the_chat_and_not_its_place_in_the_list()
    {
        var first = Said("first");
        var second = Said("second");
        var before = Library.List(ArchiveFilters.All, null, 10);

        var renamed = Library.Update(first, "A name", archived: null)!;
        var archived = Library.Update(first, title: null, archived: true)!;
        var again = Library.Update(first, title: null, archived: true)!;
        var restored = Library.Update(first, title: null, archived: false)!;

        Assert.Equal("A name", renamed.Title);
        Assert.Null(renamed.ArchivedAt);
        Assert.Equal("A name", archived.Title);
        Assert.NotNull(archived.ArchivedAt);
        Assert.Equal(archived.ArchivedAt, again.ArchivedAt);
        Assert.Null(restored.ArchivedAt);
        Assert.Equal("A name", restored.Title);
        Assert.Equal(before.Select(c => c.Id), Library.List(ArchiveFilters.All, null, 10).Select(c => c.Id));
        Assert.Equal(before.Single(c => c.Id == first).UpdatedAt, restored.UpdatedAt);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Changing_nothing_or_a_chat_that_is_not_there_changes_nothing()
    {
        var chat = Said("hello");

        var unchanged = Library.Update(chat, title: null, archived: null)!;

        Assert.Null(unchanged.Title);
        Assert.Null(unchanged.ArchivedAt);
        Assert.Null(Library.Update(Guid.CreateVersion7(), "x", null));
    }

    [Fact]
    public void A_chat_is_named_once_by_the_service_and_not_over_a_name_the_user_gave()
    {
        var chat = Said("hello");
        var named = Said("other");
        Library.Update(named, "Mine", archived: null);

        Library.NameIfUnnamed(chat, "First");
        Library.NameIfUnnamed(chat, "Second");
        Library.NameIfUnnamed(named, "Not this");

        Assert.Equal("First", Library.Detail(chat)!.Summary.Title);
        Assert.Equal("Mine", Library.Detail(named)!.Summary.Title);
        Assert.False(Library.WantsTitle(chat));
        Assert.False(Library.WantsTitle(named));
        Assert.True(Library.WantsTitle(Said("third")));
    }

    [Fact]
    public void The_first_exchange_is_the_first_question_and_the_first_reply_that_calls_no_tool()
    {
        var chat = Conversations.Create(null).Id;
        var turn = Conversations.PostMessage(chat, "first question")!.TurnId;
        Conversations.StartTurn(chat, turn, "p:m");
        Assert.Null(Library.FirstExchange(chat));

        Conversations.CompleteStep(
            chat,
            new MessageData(Guid.CreateVersion7(), turn, MessageRoles.Assistant, "Let me look."),
            [new ToolCall("c1", "read_file", "{}")],
            usage: null);
        Assert.Null(Library.FirstExchange(chat));

        Conversations.CompleteTurn(chat, new MessageData(Guid.CreateVersion7(), turn, MessageRoles.Assistant, "The answer."), usage: null);
        Conversations.PostMessage(chat, "second question");

        Assert.Equal(("first question", "The answer."), Library.FirstExchange(chat));
        Assert.Null(Library.FirstExchange(Guid.CreateVersion7()));
    }

    [Fact]
    public async Task A_chat_read_while_a_reply_is_stored_has_it_or_says_where_to_follow_from()
    {
        var chat = Conversations.Create(spaceId: null).Id;
        void Turn()
        {
            var turn = Conversations.PostMessage(chat, "question")!.TurnId;
            Conversations.StartTurn(chat, turn, "p:m");
            Conversations.CompleteTurn(chat, new MessageData(Guid.CreateVersion7(), turn, MessageRoles.Assistant, "answer"), usage: null);
        }

        Turn();
        // Every turn appends as many events as this one, so the number of the last says how many replies are stored.
        var perTurn = Library.Detail(chat)!.LastEventSeq;
        var writing = Task.Run(
            () =>
            {
                for (var i = 0; i < 300; i++)
                {
                    Turn();
                }
            },
            TestContext.Current.CancellationToken);

        var torn = new List<(long, int)>();
        while (!writing.IsCompleted)
        {
            var detail = Library.Detail(chat)!;
            // With no turn to follow, the reader goes on from the last event, so everything up to it has to be there.
            if (detail.Active is null && detail.LastEventSeq != perTurn * (detail.Messages.Count / 2))
            {
                torn.Add((detail.LastEventSeq, detail.Messages.Count));
            }
        }

        await writing;
        Assert.Empty(torn);
    }

    [Fact]
    public void A_chat_is_read_with_its_messages_in_turn_order_tool_calls_and_results_included()
    {
        var chat = Conversations.Create(null, workingDirectory: null).Id;
        var turn = Conversations.PostMessage(chat, "read it")!.TurnId;
        // Queued behind the first turn, and stored before its reply is.
        var second = Conversations.PostMessage(chat, "and then?")!;
        Conversations.StartTurn(chat, turn, "p:m");
        var step = new MessageData(Guid.CreateVersion7(), turn, MessageRoles.Assistant, "Looking.");
        Conversations.CompleteStep(chat, step, [new ToolCall("c1", "read_file", """{"path":"a"}""")], usage: null);
        var result = new ToolCompletedData(Guid.CreateVersion7(), turn, "c1", "read_file", Failed: true, "no such file");
        Conversations.CompleteTool(chat, result);
        var final = new MessageData(Guid.CreateVersion7(), turn, MessageRoles.Assistant, "It is missing.");
        Conversations.CompleteTurn(chat, final, usage: null);

        var detail = Library.Detail(chat)!;

        Assert.Equal(
            [
                ("user", "read it"),
                ("assistant", "Looking."),
                ("tool", "no such file"),
                ("assistant", "It is missing."),
                ("user", "and then?"),
            ],
            detail.Messages.Select(m => (m.Role, m.Content)));
        Assert.Equal(new StoredToolCall("c1", "read_file", """{"path":"a"}"""), Assert.Single(detail.Messages[1].ToolCalls!));
        Assert.Null(detail.Messages[0].ToolCalls);
        Assert.False(detail.Messages[1].Failed);
        Assert.Equal(("read_file", true), (detail.Messages[2].Tool, detail.Messages[2].Failed));
        Assert.Equal(second.MessageId, detail.Messages[4].Id);
        Assert.Equal(_store.Events.Read(chat, 0).Max(e => e.Seq), detail.LastEventSeq);
        Assert.Null(Library.Detail(Guid.CreateVersion7()));
    }

    [Fact]
    public void A_chat_with_a_turn_still_to_finish_says_where_to_follow_its_events_from()
    {
        var chat = Said("done already");
        Assert.Null(Library.Detail(chat)!.Active);

        var waiting = Conversations.PostMessage(chat, "next")!;
        var queued = Library.Detail(chat)!.Active!;
        Conversations.StartTurn(chat, waiting.TurnId, "p:m");
        var running = Library.Detail(chat)!.Active!;

        Assert.Equal(waiting.TurnId, queued.TurnId);
        Assert.Equal(queued, running);
        var replayed = _store.Events.Read(chat, queued.FollowAfter);
        Assert.Equal([EventTypes.TurnQueued, EventTypes.TurnStarted], replayed.Select(e => e.Type));
        Conversations.CompleteTurn(chat, new MessageData(Guid.CreateVersion7(), waiting.TurnId, MessageRoles.Assistant, "ok"), null);
        Assert.Null(Library.Detail(chat)!.Active);
    }

    [Fact]
    public void Deleting_a_chat_removes_it_from_search_and_the_long_tool_output_kept_for_it()
    {
        var chat = Said("pumpkin");
        var other = Said("pumpkin too");
        var turn = Conversations.PostMessage(chat, "more")!.TurnId;
        Conversations.StartTurn(chat, turn, "p:m");
        var kept = Guid.CreateVersion7();
        var keptOther = Guid.CreateVersion7();
        Conversations.CompleteTool(chat, new ToolCompletedData(kept, turn, "c", "shell", false, "x"));
        Directory.CreateDirectory(_store.ToolOutputDirectory);
        File.WriteAllText(Path.Combine(_store.ToolOutputDirectory, $"{kept}.txt"), "whole output");
        File.WriteAllText(Path.Combine(_store.ToolOutputDirectory, $"{keptOther}.txt"), "another chat's");
        Conversations.CompleteTurn(chat, new MessageData(Guid.CreateVersion7(), turn, MessageRoles.Assistant, "done"), null);

        Assert.Equal(DeleteOutcome.Deleted, Library.Delete(chat));

        Assert.Null(Library.Detail(chat));
        Assert.Equal([other], Ids("pumpkin"));
        Assert.False(File.Exists(Path.Combine(_store.ToolOutputDirectory, $"{kept}.txt")));
        Assert.True(File.Exists(Path.Combine(_store.ToolOutputDirectory, $"{keptOther}.txt")));
        using var connection = _store.Database.Open();
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT count(*) FROM events WHERE conversation_id = @chat", new { chat }));
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT count(*) FROM messages WHERE conversation_id = @chat", new { chat }));
        // The index agrees with the table: nothing is left over from the deleted messages.
        Assert.Equal(
            connection.ExecuteScalar<int>("SELECT count(*) FROM messages WHERE role IN ('user', 'assistant')"),
            connection.ExecuteScalar<int>("SELECT count(*) FROM messages_fts_docsize"));
    }

    [Fact]
    public void A_chat_with_a_turn_waiting_or_running_is_not_deleted_and_an_unknown_one_is_said_to_be()
    {
        var chat = Said("busy");
        var waiting = Conversations.PostMessage(chat, "wait")!;

        Assert.Equal(DeleteOutcome.Busy, Library.Delete(chat));
        Conversations.StartTurn(chat, waiting.TurnId, "p:m");
        Assert.Equal(DeleteOutcome.Busy, Library.Delete(chat));
        Conversations.AbandonTurn(chat, waiting.TurnId, TurnStatuses.Interrupted);

        Assert.Equal(DeleteOutcome.Deleted, Library.Delete(chat));
        Assert.Equal(DeleteOutcome.Unknown, Library.Delete(chat));
    }

    [Fact]
    public void A_chat_is_exported_as_Markdown_with_its_tool_calls_and_a_fence_that_what_is_quoted_cannot_end()
    {
        var chat = Conversations.Create(null).Id;
        var turn = Conversations.PostMessage(chat, "show me ``` code")!.TurnId;
        Conversations.StartTurn(chat, turn, "p:m");
        Conversations.CompleteStep(
            chat,
            new MessageData(Guid.CreateVersion7(), turn, MessageRoles.Assistant, ""),
            [new ToolCall("c1", "shell", """{"command":"echo `hi`"}""")],
            usage: null);
        Conversations.CompleteTool(chat, new ToolCompletedData(Guid.CreateVersion7(), turn, "c1", "shell", false, "line one\n````\nline two\n"));
        Conversations.CompleteTurn(chat, new MessageData(Guid.CreateVersion7(), turn, MessageRoles.Assistant, "Done.\n"), null);
        Library.Update(chat, "  Odd\ttitle ", archived: null);
        var detail = Library.Detail(chat)!;

        var markdown = ConversationExport.ToMarkdown(detail);

        Assert.Equal(
            $"# Odd title\n\n- Started: {detail.Summary.CreatedAt.UtcDateTime:yyyy-MM-dd HH:mm} UTC\n"
            + $"- Last active: {detail.Summary.UpdatedAt.UtcDateTime:yyyy-MM-dd HH:mm} UTC\n"
            + "\n"
            + "## You\n\nshow me ``` code\n\n"
            + "### Tool call: shell\n\n```\n{\"command\":\"echo `hi`\"}\n```\n\n"
            + "### Tool result: shell\n\n`````\nline one\n````\nline two\n`````\n\n"
            + "## Enkidu\n\nDone.\n",
            markdown);
    }

    [Fact]
    public void An_export_of_a_chat_without_a_title_uses_what_was_first_said_and_marks_failed_calls()
    {
        var chat = Said("What is the plan?");
        var turn = Conversations.PostMessage(chat, "again")!.TurnId;
        Conversations.StartTurn(chat, turn, "p:m");
        Conversations.CompleteTool(chat, new ToolCompletedData(Guid.CreateVersion7(), turn, "c", "web_fetch", true, "refused"));

        var markdown = ConversationExport.ToMarkdown(Library.Detail(chat)!);

        Assert.StartsWith("# What is the plan?\n", markdown);
        Assert.Contains("### Tool result: web_fetch (failed)\n\n```\nrefused\n```\n", markdown);
    }

    [Fact]
    public void An_export_names_the_folder_and_model_and_heads_an_answer_that_also_calls_a_tool()
    {
        var at = new DateTimeOffset(2026, 3, 4, 12, 30, 0, TimeSpan.Zero);
        var summary = new ConversationSummary(
            Guid.CreateVersion7(), null, null, at, at, null, WorkingDirectory: "C:\\work", Model: "p:m");
        var turn = Guid.CreateVersion7();
        var calls = new[] { new StoredToolCall("c", "read_file", "{}") };
        var detail = new ConversationDetail(
            summary,
            [
                new StoredMessage(Guid.CreateVersion7(), turn, MessageRoles.Assistant, "Looking.", at, calls, null, false),
                new StoredMessage(Guid.CreateVersion7(), turn, MessageRoles.Tool, "text", at, null, null, false),
            ],
            LastEventSeq: 0,
            Active: null);

        Assert.Equal(
            "# Untitled chat\n\n- Started: 2026-03-04 12:30 UTC\n- Last active: 2026-03-04 12:30 UTC\n"
            + "- Working folder: C:\\work\n- Model: p:m\n"
            + "\n## Enkidu\n\nLooking.\n"
            + "\n### Tool call: read_file\n\n```\n{}\n```\n"
            + "\n### Tool result: tool\n\n```\ntext\n```\n",
            ConversationExport.ToMarkdown(detail));
    }

    private Guid[] Ids(string query) => [.. Library.List(ArchiveFilters.All, query, 10).Select(c => c.Id)];

    // A finished exchange in a new chat.
    private Guid Said(string said, string reply = "Noted.")
    {
        var chat = Conversations.Create(null).Id;
        var turn = Conversations.PostMessage(chat, said)!.TurnId;
        Conversations.StartTurn(chat, turn, "p:m");
        Conversations.CompleteTurn(chat, new MessageData(Guid.CreateVersion7(), turn, MessageRoles.Assistant, reply), null);
        return chat;
    }
}
