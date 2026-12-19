using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Changes;
using Enkidu.Core.Knowledge;
using Enkidu.Core.Models;
using Enkidu.Core.Spaces;
using Enkidu.Core.Team;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class UndoTests : IDisposable
{
    private readonly TemporaryStore _store = new();
    private readonly TeamEditor _team;
    private readonly KnowledgeEditor _knowledge;

    public UndoTests()
    {
        _team = new TeamEditor(_store.Paths, ["read_file"], TimeProvider.System, _store.Changes);
        _knowledge = new KnowledgeEditor(_store.Paths, TimeProvider.System, _store.Changes);
    }

    public void Dispose() => _store.Dispose();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private string Home(string path) => Path.Combine(_store.Paths.Home, path);

    private Guid Latest() => _store.Changes.List(null, null, 1)[0].Id;

    private TeamException Refusal(Guid id)
    {
        var refused = Assert.Throws<TeamException>(() => _store.Changes.Undo(id));
        Assert.Equal(ErrorCodes.UndoRefused, refused.Code);
        return refused;
    }

    private Task<ToolOutput> Memory(string arguments) =>
        MemoryTool.Create(_store.Paths, _store.Changes).RunAsync(JsonElement.Parse(arguments), new ToolContext(null), Cancellation);

    private string[] Removed() => Directory.Exists(Home("removed")) ? Directory.GetFileSystemEntries(Home("removed"), "*", SearchOption.AllDirectories) : [];

    [Fact]
    public void A_space_and_an_agent_that_were_made_are_moved_away_and_kept()
    {
        _team.Make(editor => editor.Create(TeamKind.Space, "work", new(Description: "Work.")));
        _team.Make(editor => editor.Create(TeamKind.Agent, "work:writer", new(Description: "Writes.")));

        _store.Changes.Undo(Latest());

        Assert.False(Directory.Exists(Home("spaces/work/agents/writer")));
        Assert.True(File.Exists(Home("spaces/work/SPACE.md")));
        Assert.Single(Removed(), path => path.EndsWith("AGENT.md", StringComparison.Ordinal) && path.Contains("-undone", StringComparison.Ordinal));
        Assert.Contains("name: writer", File.ReadAllText(Directory.GetFiles(Home("removed"), "AGENT.md", SearchOption.AllDirectories).Single()), StringComparison.Ordinal);
    }

    [Fact]
    public void A_space_that_was_made_is_refused_once_something_was_done_in_it_and_the_refusal_names_what_to_undo_first()
    {
        _team.Make(editor => editor.Create(TeamKind.Space, "work", new(Description: "Work.")));
        var space = Latest();
        _team.Make(editor => editor.Create(TeamKind.Agent, "work:writer", new(Description: "Writes.")));
        var agent = Latest();

        var refused = Refusal(space);

        Assert.Contains("spaces/work has been used since.", refused.Message);
        Assert.Contains($"\"Created the agent work:writer\" ({agent}) came after it. Undo that first", refused.Message);
        _store.Changes.Undo(agent);
        _store.Changes.Undo(space);
        Assert.False(Directory.Exists(Home("spaces/work")));
    }

    [Fact]
    public void An_edit_of_an_agent_is_put_back_byte_for_byte_and_refused_when_the_file_was_changed_since()
    {
        _team.Make(editor => editor.Create(TeamKind.Agent, "writer", new(Description: "Writes.")));
        var original = File.ReadAllText(Home("agents/writer/AGENT.md"));
        _team.Make(editor => editor.Edit(TeamKind.Agent, "writer", new(Description: "Writes more.")));
        var edit = Latest();
        _team.Make(editor => editor.Edit(TeamKind.Agent, "writer", new(Description: "Writes most.")));
        var later = Latest();

        var refused = Refusal(edit);
        Assert.Contains("agents/writer/AGENT.md has been changed since.", refused.Message);
        Assert.Contains($"({later}) came after it", refused.Message);

        _store.Changes.Undo(later);
        _store.Changes.Undo(edit);
        Assert.Equal(original, File.ReadAllText(Home("agents/writer/AGENT.md")));
    }

    [Fact]
    public void A_file_edited_by_hand_after_a_change_is_refused_and_one_that_is_gone_is_too()
    {
        _team.Make(editor => editor.Create(TeamKind.Agent, "writer", new(Description: "Writes.")));
        _team.Make(editor => editor.Edit(TeamKind.Agent, "writer", new(Description: "Writes more.")));
        var edit = Latest();
        File.AppendAllText(Home("agents/writer/AGENT.md"), "\nBy hand.\n");

        Assert.Contains("has been changed since", Refusal(edit).Message);
        Assert.Contains("Change the files by hand.", Refusal(edit).Message);

        File.Delete(Home("agents/writer/AGENT.md"));
        Assert.Contains("is no longer there", Refusal(edit).Message);
    }

    [Fact]
    public void A_rename_is_moved_back_with_the_files_that_named_the_agent_and_is_refused_when_the_old_name_is_taken()
    {
        _team.Make(editor => editor.Create(TeamKind.Agent, "writer", new(Description: "Writes.")));
        _team.Make(editor => editor.Create(TeamKind.Agent, "planner", new(Description: "Plans.", DelegatesTo: ["writer"])));
        var planner = File.ReadAllText(Home("agents/planner/AGENT.md"));
        var writer = File.ReadAllText(Home("agents/writer/AGENT.md"));
        _team.Make(editor => editor.Edit(TeamKind.Agent, "writer", new(Name: "scribe")));
        var rename = Latest();
        _team.Make(editor => editor.Create(TeamKind.Agent, "writer", new(Description: "Another.")));

        Assert.Contains("agents/writer is taken by something else now.", Refusal(rename).Message);

        _store.Changes.Undo(Latest());
        _store.Changes.Undo(rename);
        Assert.Equal((planner, writer), (File.ReadAllText(Home("agents/planner/AGENT.md")), File.ReadAllText(Home("agents/writer/AGENT.md"))));
        Assert.False(Directory.Exists(Home("agents/scribe")));
    }

    [Fact]
    public void A_removed_agent_comes_back_from_where_it_was_moved_and_a_second_undo_is_refused()
    {
        _team.Make(editor => editor.Create(TeamKind.Agent, "writer", new(Description: "Writes.")));
        var original = File.ReadAllText(Home("agents/writer/AGENT.md"));
        File.WriteAllText(Home("agents/writer/MEMORY.md"), "- Likes tea\n");
        _team.Make(editor => editor.Remove(TeamKind.Agent, "writer"));
        var removal = Latest();

        _store.Changes.Undo(removal);

        Assert.Equal(original, File.ReadAllText(Home("agents/writer/AGENT.md")));
        Assert.Equal("- Likes tea\n", File.ReadAllText(Home("agents/writer/MEMORY.md")));
        Assert.Contains("was already undone", Refusal(removal).Message);
    }

    [Fact]
    public void A_removed_agent_is_not_brought_back_over_what_was_made_in_its_place()
    {
        _team.Make(editor => editor.Create(TeamKind.Agent, "writer", new(Description: "Writes.")));
        _team.Make(editor => editor.Remove(TeamKind.Agent, "writer"));
        var removal = Latest();
        _team.Make(editor => editor.Create(TeamKind.Agent, "writer", new(Description: "A new one.")));

        Assert.Contains("agents/writer is taken", Refusal(removal).Message);
        Assert.Contains("A new one.", File.ReadAllText(Home("agents/writer/AGENT.md")));
    }

    [Fact]
    public void A_document_that_was_added_is_moved_away_with_the_topic_folder_it_made_and_comes_back_when_the_undo_is_undone()
    {
        _knowledge.Make(editor => editor.Add(null, "career/cv", "Work history.", "Ten years."));
        var added = Latest();
        var text = File.ReadAllText(Home("knowledge/career/cv.md"));

        _store.Changes.Undo(added);

        Assert.False(Directory.Exists(Home("knowledge/career")));
        Assert.Single(Removed(), path => path.EndsWith("cv.md", StringComparison.Ordinal));
        var undo = Latest();
        Assert.Equal($"Undid: Added the document career/cv to the knowledge that works everywhere", _store.Changes.List(null, null, 1)[0].Summary);
        Assert.Equal(added, _store.Changes.List(null, null, 1)[0].UndoesId);

        _store.Changes.Undo(undo);

        Assert.Equal(text, File.ReadAllText(Home("knowledge/career/cv.md")));
        Assert.Null(_store.Changes.List(null, null, 10).Single(change => change.Id == added).UndoneAt);
        _store.Changes.Undo(added);
        Assert.False(File.Exists(Home("knowledge/career/cv.md")));
    }

    [Fact]
    public void A_document_that_was_changed_moved_and_retired_is_put_back_each_time()
    {
        _knowledge.Make(editor => editor.Add(null, "career/cv", "Work history.", "Ten years."));
        var original = File.ReadAllText(Home("knowledge/career/cv.md"));
        _knowledge.Make(editor => editor.Update(null, "career/cv", null, "Twelve years."));
        var updated = File.ReadAllText(Home("knowledge/career/cv.md"));
        _knowledge.Make(editor => editor.Move(null, "career/cv", "work/resume"));
        _knowledge.Make(editor => editor.Retire(null, "work/resume"));

        _store.Changes.Undo(Latest());
        Assert.Equal(updated, File.ReadAllText(Home("knowledge/work/resume.md")));
        Assert.False(Directory.Exists(Home("knowledge/removed")));

        _store.Changes.Undo(_store.Changes.List(null, null, 10).First(change => change.Summary.StartsWith("Moved", StringComparison.Ordinal) && change.UndoneAt is null).Id);
        Assert.Equal(updated, File.ReadAllText(Home("knowledge/career/cv.md")));
        Assert.False(Directory.Exists(Home("knowledge/work")));

        _store.Changes.Undo(_store.Changes.List(null, null, 10).First(change => change.Summary.StartsWith("Changed", StringComparison.Ordinal) && change.UndoneAt is null).Id);
        Assert.Equal(original, File.ReadAllText(Home("knowledge/career/cv.md")));
    }

    [Fact]
    public void A_moved_document_that_is_gone_from_where_it_was_moved_to_is_refused()
    {
        _knowledge.Make(editor => editor.Add(null, "note", "A note.", "One."));
        _knowledge.Make(editor => editor.Move(null, "note", "other"));
        var moved = Latest();
        File.Delete(Home("knowledge/other.md"));

        Assert.Contains("knowledge/other.md is no longer there.", Refusal(moved).Message);
        Assert.False(File.Exists(Home("knowledge/note.md")));
    }

    [Fact]
    public void A_retired_document_is_not_brought_back_over_one_written_in_its_place()
    {
        _knowledge.Make(editor => editor.Add(null, "note", "A note.", "One."));
        _knowledge.Make(editor => editor.Retire(null, "note"));
        var retired = Latest();
        _knowledge.Make(editor => editor.Add(null, "note", "A new note.", "Two."));

        Assert.Contains("knowledge/note.md is taken by something else now.", Refusal(retired).Message);
    }

    [Fact]
    public async Task A_memory_line_is_taken_back_wherever_it_now_is_whatever_else_was_saved_since()
    {
        await Memory("""{"target":"user","action":"add","text":"Likes tea"}""");
        var tea = Latest();
        await Memory("""{"target":"user","action":"add","text":"Lives in Pune"}""");

        _store.Changes.Undo(tea);

        var text = File.ReadAllText(_store.Paths.UserFile);
        Assert.DoesNotContain("Likes tea", text);
        Assert.Contains("- Lives in Pune\n", text);
    }

    [Fact]
    public async Task A_memory_line_that_was_replaced_is_swapped_back_and_one_that_was_removed_is_added_again()
    {
        await Memory("""{"target":"user","action":"add","text":"Likes tea"}""");
        await Memory("""{"target":"user","action":"replace","match":"tea","text":"Likes coffee"}""");
        var replace = Latest();
        await Memory("""{"target":"user","action":"remove","match":"coffee"}""");
        var remove = Latest();

        _store.Changes.Undo(remove);
        Assert.Contains("- Likes coffee\n", File.ReadAllText(_store.Paths.UserFile));
        _store.Changes.Undo(replace);

        var text = File.ReadAllText(_store.Paths.UserFile);
        Assert.Contains("- Likes tea\n", text);
        Assert.DoesNotContain("coffee", text);
    }

    [Fact]
    public async Task A_memory_line_is_not_taken_back_when_it_is_gone_or_there_twice_or_was_put_back()
    {
        await Memory("""{"target":"user","action":"add","text":"Likes tea"}""");
        var added = Latest();
        File.WriteAllText(_store.Paths.UserFile, "- Likes tea\n- Likes tea\n");
        Assert.Contains("is in USER.md more than once", Refusal(added).Message);

        File.WriteAllText(_store.Paths.UserFile, "- Something else\n");
        Assert.Contains("is no longer in USER.md", Refusal(added).Message);

        await Memory("""{"target":"user","action":"remove","match":"else"}""");
        var removed = Latest();
        File.WriteAllText(_store.Paths.UserFile, "- Something else\n");
        Assert.Contains("is already in USER.md", Refusal(removed).Message);
    }

    [Fact]
    public async Task A_memory_file_that_would_grow_past_its_limit_is_not_given_back_a_line()
    {
        await Memory("""{"target":"user","action":"add","text":"Likes tea"}""");
        await Memory("""{"target":"user","action":"remove","match":"tea"}""");
        var removed = Latest();
        File.WriteAllText(_store.Paths.UserFile, string.Concat(Enumerable.Repeat("- " + new string('x', 98) + "\n", 60)));

        Assert.Contains("would then hold more than the 6000 characters", Refusal(removed).Message);
    }

    [Fact]
    public async Task A_memory_file_with_windows_line_breaks_keeps_them_through_an_undo()
    {
        File.WriteAllText(_store.Paths.UserFile, "- One\r\n");
        await Memory("""{"target":"user","action":"add","text":"Two"}""");
        var added = Latest();
        Assert.Equal("- One\r\n- Two\r\n", File.ReadAllText(_store.Paths.UserFile));

        _store.Changes.Undo(added);

        Assert.Equal("- One\r\n", File.ReadAllText(_store.Paths.UserFile));
    }

    [Fact]
    public async Task A_file_a_tool_made_is_moved_away_and_one_it_replaced_is_given_back()
    {
        var sandbox = Sandbox.ForTests(new SandboxSettings(), [], []);
        var write = WriteFileTool.Create(sandbox, _store.Paths, changes: _store.Changes);
        var file = Home("skills/tidy/SKILL.md");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);

        await write.RunAsync(JsonSerializer.SerializeToElement(new { path = file, content = "one\r\n" }), new ToolContext(null), Cancellation);
        var made = Latest();
        await write.RunAsync(JsonSerializer.SerializeToElement(new { path = file, content = "two\r\n" }), new ToolContext(null), Cancellation);
        var replaced = Latest();

        Assert.Contains("has been changed since", Refusal(made).Message);
        _store.Changes.Undo(replaced);
        Assert.Equal("one\r\n", File.ReadAllText(file));
        _store.Changes.Undo(made);
        Assert.False(File.Exists(file));
        Assert.Single(Removed(), path => path.EndsWith("SKILL.md", StringComparison.Ordinal));
    }

    [Fact]
    public void An_unknown_change_is_not_found_and_a_change_made_by_a_chat_can_be_undone_by_no_chat()
    {
        var unknown = Assert.Throws<TeamException>(() => _store.Changes.Undo(Guid.NewGuid()));
        Assert.Equal(ErrorCodes.NotFound, unknown.Code);
        var chat = _store.Conversations.Create(spaceId: null);
        _knowledge.Make(editor => editor.Add(null, "note", "A note.", "One."), new ChangeOrigin(chat.Id));

        _store.Changes.Undo(Latest());

        Assert.Null(_store.Changes.List(null, null, 1)[0].ConversationId);
    }

    [Fact]
    public void A_path_that_goes_through_a_link_is_refused()
    {
        _knowledge.Make(editor => editor.Add(null, "career/cv", "Work history.", "Ten years."));
        var added = Latest();
        var outside = Directory.CreateTempSubdirectory("enkidu-outside-").FullName;
        try
        {
            File.Move(Home("knowledge/career/cv.md"), Path.Combine(outside, "cv.md"));
            Directory.Delete(Home("knowledge/career"));
            try
            {
                Directory.CreateSymbolicLink(Home("knowledge/career"), outside);
            }
            catch (IOException)
            {
                Assert.Skip("Making a link needs more rights on Windows.");
            }

            Assert.Contains("goes through a link", Refusal(added).Message);
            Assert.True(File.Exists(Path.Combine(outside, "cv.md")));
        }
        finally
        {
            if (Directory.Exists(Home("knowledge/career")))
            {
                Directory.Delete(Home("knowledge/career"));
            }

            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public void A_refused_undo_changes_nothing_and_leaves_no_row()
    {
        _knowledge.Make(editor => editor.Add(null, "career/cv", "Work history.", "Ten years."));
        _knowledge.Make(editor => editor.Update(null, "career/cv", null, "Twelve years."));
        var update = Latest();
        _knowledge.Make(editor => editor.Update(null, "career/cv", null, "Fourteen years."));
        var rows = _store.Changes.List(null, null, 10).Count;

        Refusal(update);

        Assert.Equal(rows, _store.Changes.List(null, null, 10).Count);
        Assert.Contains("Fourteen years.", File.ReadAllText(Home("knowledge/career/cv.md")));
        Assert.Null(_store.Changes.List(null, null, 10).Single(change => change.Id == update).UndoneAt);
    }
}
