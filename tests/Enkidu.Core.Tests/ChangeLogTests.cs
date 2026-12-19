using System.Text.Json;
using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Changes;
using Enkidu.Core.Conversations;
using Enkidu.Core.Knowledge;
using Enkidu.Core.Spaces;
using Enkidu.Core.Team;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class ChangeLogTests : IDisposable
{
    private readonly TemporaryStore _store = new();
    private readonly TeamEditor _team;
    private readonly KnowledgeEditor _knowledge;

    public ChangeLogTests()
    {
        _team = new TeamEditor(_store.Paths, ["read_file"], TimeProvider.System, _store.Changes);
        _knowledge = new KnowledgeEditor(_store.Paths, TimeProvider.System, _store.Changes);
    }

    public void Dispose() => _store.Dispose();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public void Each_action_of_the_team_editor_is_recorded_with_what_it_did_to_the_files()
    {
        _team.Make(editor => editor.Create(TeamKind.Space, "work", new(Description: "Work.")));
        var space = SpaceLibrary.Scan(_store.Paths).Spaces.Single().Id;
        _team.Make(editor => editor.Create(TeamKind.Agent, "work:writer", new(Description: "Writes.")));
        _team.Make(editor => editor.Edit(TeamKind.Agent, "work:writer", new(Description: "Writes more.")));
        _team.Make(editor => editor.Edit(TeamKind.Agent, "work:writer", new(Name: "scribe")));
        _team.Make(editor => editor.Remove(TeamKind.Agent, "work:scribe"));

        var rows = Rows();

        Assert.Equal(
            [
                (ChangeKinds.Space, space, "Created the space work"),
                (ChangeKinds.Agent, space, "Created the agent work:writer"),
                (ChangeKinds.Agent, space, "Changed the agent work:writer"),
                (ChangeKinds.Agent, space, "Renamed the agent work:writer to work:scribe"),
                (ChangeKinds.Agent, space, "Removed the agent work:scribe"),
            ],
            rows.Select(row => (row.Kind, row.SpaceId, row.Summary)));
        var made = rows[1].Detail;
        Assert.Equal([new FolderMove(null, "spaces/work/agents/writer")], made.Moves);
        var file = Assert.Single(made.Files);
        Assert.Equal("spaces/work/agents/writer/AGENT.md", file.Path);
        Assert.Null(file.Before);
        Assert.Contains("description: Writes.", file.After);
        Assert.Contains("id: ", file.After);
        var changed = Assert.Single(rows[2].Detail.Files);
        Assert.Equal(("spaces/work/agents/writer/AGENT.md", true, true), (changed.Path, changed.Before!.Contains("description: Writes."), changed.After.Contains("description: Writes more.")));
        var renamed = rows[3].Detail;
        Assert.Equal([new FolderMove("spaces/work/agents/writer", "spaces/work/agents/scribe")], renamed.Moves);
        var renamedFile = Assert.Single(renamed.Files);
        Assert.Equal(("spaces/work/agents/scribe/AGENT.md", true, true), (renamedFile.Path, renamedFile.Before!.Contains("name: writer"), renamedFile.After.Contains("name: scribe")));
        var removed = Assert.Single(rows[4].Detail.Moves);
        Assert.Equal("spaces/work/agents/scribe", removed.From);
        Assert.StartsWith("removed/", removed.To);
        Assert.Empty(rows[4].Detail.Files);
    }

    [Fact]
    public void A_rename_records_the_files_that_name_the_agent_where_they_are_after_the_move()
    {
        _team.Make(editor => editor.Create(TeamKind.Agent, "writer", new(Description: "Writes.")));
        _team.Make(editor => editor.Create(TeamKind.Agent, "planner", new(Description: "Plans.", DelegatesTo: ["writer"])));

        _team.Make(editor => editor.Edit(TeamKind.Agent, "writer", new(Name: "scribe")));

        var files = Rows()[^1].Detail.Files;
        Assert.Equal(["agents/scribe/AGENT.md", "agents/planner/AGENT.md"], files.Select(file => file.Path));
        Assert.Contains("- scribe", files[1].After);
        Assert.Contains("- writer", files[1].Before!);
    }

    [Fact]
    public void Each_action_of_the_knowledge_editor_is_recorded_below_the_knowledge_folder_it_belongs_to()
    {
        _knowledge.Make(editor => editor.Add(null, "career/cv", "Work history.", "Ten years."));
        _team.Make(editor => editor.Create(TeamKind.Space, "work", new(Description: "Work.")));
        _knowledge.Make(editor => editor.Add("work", "notes", "Notes.", "One."));
        _knowledge.Make(editor => editor.Update(null, "career/cv", null, "Twelve years."));
        _knowledge.Make(editor => editor.Move(null, "career/cv", "career/resume"));
        _knowledge.Make(editor => editor.Retire(null, "career/resume"));

        var rows = Rows().Where(row => row.Kind == ChangeKinds.Knowledge).ToList();

        var space = SpaceLibrary.Scan(_store.Paths).Spaces.Single().Id;
        Assert.Equal([null, space, null, null, null], rows.Select(row => row.SpaceId));
        Assert.Equal(
            [
                "Added the document career/cv to the knowledge that works everywhere",
                "Added the document notes to the knowledge of the space work",
                "Changed the document career/cv of the knowledge that works everywhere",
                "Moved the document career/cv of the knowledge that works everywhere to career/resume",
                "Retired the document career/resume of the knowledge that works everywhere",
            ],
            rows.Select(row => row.Summary));
        Assert.Equal(
            ["knowledge", "spaces/work/knowledge", "knowledge", "knowledge", "knowledge"], rows.Select(row => row.Detail.Root));
        var added = Assert.Single(rows[0].Detail.Files);
        Assert.Equal(("knowledge/career/cv.md", null), (added.Path, added.Before));
        var updated = Assert.Single(rows[2].Detail.Files);
        Assert.Contains("Ten years.", updated.Before!);
        Assert.Contains("Twelve years.", updated.After);
        Assert.Equal([new FolderMove("knowledge/career/cv.md", "knowledge/career/resume.md")], rows[3].Detail.Moves);
        var retired = Assert.Single(rows[4].Detail.Moves);
        Assert.Equal("knowledge/career/resume.md", retired.From);
        Assert.StartsWith("knowledge/removed/career/resume-", retired.To);
    }

    [Fact]
    public void A_change_the_editor_refuses_leaves_no_row()
    {
        _team.Make(editor => editor.Create(TeamKind.Agent, "writer", new(Description: "Writes.")));

        Assert.Throws<TeamException>(() => _team.Make(editor => editor.Create(TeamKind.Agent, "writer", new(Description: "Again."))));

        Assert.Single(Rows());
    }

    [Fact]
    public void A_change_that_cannot_be_written_leaves_no_row_and_no_file()
    {
        var change = new HomeChange(
            ChangeKinds.Memory, null, "Cannot", "Cannot.",
            new ChangeDetail([new FolderMove("not-there", "moved")], [new FileEdit("USER.md", null, "text")]));

        Assert.ThrowsAny<IOException>(() => _store.Changes.Make(() => change, default));

        Assert.Empty(Rows());
        Assert.DoesNotContain("text", File.ReadAllText(_store.Paths.UserFile));
    }

    [Fact]
    public void A_record_that_points_out_of_the_home_folder_is_not_made()
    {
        var change = new HomeChange(
            ChangeKinds.Memory, null, "Out", "Out.", new ChangeDetail([], [new FileEdit("../outside.md", null, "text")]));

        Assert.Throws<InvalidDataException>(() => _store.Changes.Make(() => change, default));

        Assert.Empty(Rows());
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(_store.Paths.Home)!, "outside.md")));
    }

    [Fact]
    public void A_change_made_in_a_chat_names_the_chat_and_its_agent_and_outlives_the_chat()
    {
        var agent = Guid.CreateVersion7();
        var chat = _store.Conversations.Create(spaceId: null, workingDirectory: null, agentId: agent, title: "Setting up");

        _knowledge.Make(editor => editor.Add(null, "note", "A note.", "Text."), new ChangeOrigin(chat.Id));
        var listed = Assert.Single(_store.Changes.List(null, null, 10));
        Assert.Equal((chat.Id, "Setting up", agent), (listed.ConversationId, listed.ConversationTitle, listed.AgentId));

        Assert.Equal(DeleteOutcome.Deleted, _store.Library.Delete(chat.Id));
        var afterwards = Assert.Single(_store.Changes.List(null, null, 10));
        Assert.Equal((listed.Id, null, null, agent), (afterwards.Id, afterwards.ConversationId, afterwards.ConversationTitle, afterwards.AgentId));
    }

    [Fact]
    public void A_change_asked_for_with_a_command_names_no_chat_and_one_from_a_chat_that_is_not_there_is_still_made()
    {
        _knowledge.Make(editor => editor.Add(null, "first", "One.", "Text."));
        _knowledge.Make(editor => editor.Add(null, "second", "Two.", "Text."), new ChangeOrigin(Guid.NewGuid()));

        var listed = _store.Changes.List(null, null, 10);

        Assert.Equal(2, listed.Count);
        Assert.All(listed, change => Assert.Null(change.ConversationId));
    }

    [Fact]
    public async Task A_call_of_a_tool_in_a_chat_is_recorded_with_that_chat()
    {
        var chat = _store.Conversations.Create(spaceId: null);
        var context = new ToolContext(null, ConversationId: chat.Id);
        var manage = ManageTool.Create(_team, new Core.Tasks.TaskEditor(_store.Paths, new Core.Tasks.TaskStore(_store.Database, TimeProvider.System), TimeProvider.System));
        var knowledge = KnowledgeTool.Create(_knowledge);

        await manage.RunAsync(JsonElement.Parse("""{"action":"create","kind":"agent","name":"writer","description":"Writes."}"""), context, Cancellation);
        await knowledge.RunAsync(JsonElement.Parse("""{"action":"add","where":"global","path":"note","description":"A note.","text":"Text."}"""), context, Cancellation);

        Assert.Equal([chat.Id, chat.Id], _store.Changes.List(null, null, 10).Select(change => change.ConversationId));
    }

    [Fact]
    public async Task Two_changes_at_the_same_moment_are_both_made_and_recorded()
    {
        await Task.WhenAll(Enumerable.Range(0, 8).Select(number => Task.Run(
            () => _knowledge.Make(editor => editor.Add(null, $"note-{number}", "A note.", "Text.")), Cancellation)));

        Assert.Equal(8, Rows().Count);
        Assert.Equal(8, KnowledgeLibrary.Scan(_store.Paths).Documents.Count);
    }

    [Fact]
    public void The_list_is_newest_first_and_can_be_limited_to_a_kind_or_a_space()
    {
        _team.Make(editor => editor.Create(TeamKind.Space, "work", new(Description: "Work.")));
        var space = SpaceLibrary.Scan(_store.Paths).Spaces.Single().Id;
        _knowledge.Make(editor => editor.Add(null, "first", "One.", "Text."));
        _knowledge.Make(editor => editor.Add("work", "second", "Two.", "Text."));

        Assert.Equal(
            ["Added the document second to the knowledge of the space work", "Added the document first to the knowledge that works everywhere", "Created the space work"],
            _store.Changes.List(null, null, 10).Select(change => change.Summary));
        Assert.Equal(
            ["Added the document first to the knowledge that works everywhere", "Added the document second to the knowledge of the space work"],
            _store.Changes.List(ChangeKinds.Knowledge, null, 10).Select(change => change.Summary).Order());
        var inSpace = _store.Changes.List(null, space, 10);
        Assert.Equal(["Added the document second to the knowledge of the space work", "Created the space work"], inSpace.Select(change => change.Summary));
        Assert.All(inSpace, change => Assert.Equal("work", change.Space));
        Assert.Single(_store.Changes.List(null, null, 1));
    }

    [Fact]
    public void One_change_is_shown_with_what_it_did_to_the_files_and_an_unknown_one_is_not_found()
    {
        _knowledge.Make(editor => editor.Add(null, "career/cv", "Work history.", "Ten years."));
        _knowledge.Make(editor => editor.Update(null, "career/cv", null, "Twelve years."));
        _knowledge.Make(editor => editor.Move(null, "career/cv", "career/resume"));
        var changes = _store.Changes.List(null, null, 10);

        var moved = _store.Changes.Find(changes[0].Id)!;
        var updated = _store.Changes.Find(changes[1].Id)!;
        var added = _store.Changes.Find(changes[2].Id)!;

        Assert.Equal(changes[0], moved.Change);
        Assert.Equal("Moved knowledge/career/cv.md to knowledge/career/resume.md.", moved.Diff);
        Assert.StartsWith("knowledge/career/cv.md:\n@@ ", updated.Diff);
        Assert.Contains("- Ten years.", updated.Diff);
        Assert.Contains("+ Twelve years.", updated.Diff);
        Assert.StartsWith("knowledge/career/cv.md:\n@@ new file @@\n", added.Diff);
        Assert.Contains("+ description: Work history.", added.Diff);
        Assert.Null(_store.Changes.Find(Guid.NewGuid()));
    }

    private List<Stored> Rows()
    {
        using var connection = _store.Database.Open();
        return [.. connection
            .Query<(string Kind, Guid? SpaceId, string Summary, string Detail)>(
                "SELECT kind, space_id, summary, detail FROM changes ORDER BY created_at, rowid")
            .Select(row => new Stored(row.Kind, row.SpaceId, row.Summary, JsonSerializer.Deserialize<ChangeDetail>(row.Detail, JsonSerializerOptions.Web)!))];
    }

    private sealed record Stored(string Kind, Guid? SpaceId, string Summary, ChangeDetail Detail);
}
