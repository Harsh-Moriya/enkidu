using System.Net;
using System.Net.Http.Json;
using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Changes;
using Enkidu.Core.CustomTools;
using Enkidu.Core.Storage;

namespace Enkidu.Api.Tests;

public sealed class RemovedApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync()
    {
        await _host.StartAsync();
        Directory.CreateDirectory(Path.Combine(_host.Paths.SpacesDirectory, "work"));
        File.WriteAllText(Path.Combine(_host.Paths.SpacesDirectory, "work", "SPACE.md"), $"---\nid: {Guid.CreateVersion7()}\nname: work\ndescription: Work.\n---\n");
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task A_file_of_a_space_is_listed_once_removed_and_restored_to_its_folder_with_its_row()
    {
        Put("spaces/work/files/sub/notes.txt", "kept");
        var id = (await GetAsync<AgentFileList>(ApiV1.Files)).Items.Single().Id;
        using var removed = await _host.Client.DeleteAsync(ApiV1.FileOf(id), Cancellation);

        var entry = Assert.Single((await ListAsync()).Items);
        var preview = await GetAsync<RemovedPreview>($"{ApiV1.RemovedPreviewRoute}?path={Uri.EscapeDataString(entry.Path)}");
        using var restored = await RestoreAsync(entry.Path);

        Assert.Equal((RemovedKinds.File, "notes.txt", "work", true, false, false), (entry.Kind, entry.Name, entry.Space, entry.CanRestore, entry.Taken, entry.Guessed));
        Assert.Equal("kept", preview.Text);
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        Assert.Equal("kept", File.ReadAllText(Full("spaces/work/files/sub/notes.txt")));
        var back = Assert.Single((await GetAsync<AgentFileList>(ApiV1.Files)).Items);
        Assert.Equal((id, "spaces/work/files/sub/notes.txt", FileStates.Present), (back.Id, back.Path, back.State));
        Assert.Empty((await ListAsync()).Items);
    }

    // A later file of the same name, deleted behind the catalog's back, leaves a row that still holds the name.
    [Fact]
    public async Task A_file_is_restored_where_a_later_one_was_deleted_outside_the_app()
    {
        Put("files/report.txt", "first");
        var id = (await GetAsync<AgentFileList>(ApiV1.Files)).Items.Single().Id;
        using var removed = await _host.Client.DeleteAsync(ApiV1.FileOf(id), Cancellation);
        Put("files/report.txt", "second");
        Assert.Single((await GetAsync<AgentFileList>(ApiV1.Files)).Items);
        File.Delete(Full("files/report.txt"));

        using var restored = await RestoreAsync(Assert.Single((await ListAsync()).Items).Path);

        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        Assert.Equal("first", File.ReadAllText(Full("files/report.txt")));
        var back = Assert.Single((await GetAsync<AgentFileList>(ApiV1.Files)).Items);
        Assert.Equal((id, FileStates.Present), (back.Id, back.State));
        Assert.Empty((await ListAsync()).Items);
    }

    [Fact]
    public async Task A_file_whose_folder_has_become_a_link_is_refused_with_the_reason()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs more rights on Windows.");
        Put("files/sub/notes.txt", "kept");
        var id = (await GetAsync<AgentFileList>(ApiV1.Files)).Items.Single().Id;
        using var removed = await _host.Client.DeleteAsync(ApiV1.FileOf(id), Cancellation);
        Directory.Delete(Full("files/sub"));
        Directory.CreateSymbolicLink(Full("files/sub"), Full("tasks"));

        using var refused = await RestoreAsync(Assert.Single((await ListAsync()).Items).Path);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
    }

    [Fact]
    public async Task A_task_is_restored_on_hold_and_refused_while_its_name_is_taken()
    {
        Put("tasks/nightly.md", "---\nname: nightly\ntitle: Nightly\ncron: \"0 2 * * *\"\n---\nTidy.");
        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("nightly"), null, Cancellation);
        using var removed = await _host.Client.DeleteAsync($"{ApiV1.Tasks}/nightly", Cancellation);
        var entry = Assert.Single((await ListAsync()).Items);

        Put("tasks/nightly.md", "---\nname: nightly\ntitle: Another\n---\nOther.");
        var taken = Assert.Single((await ListAsync()).Items);
        using var refused = await RestoreAsync(entry.Path);
        File.Delete(Full("tasks/nightly.md"));
        using var restored = await RestoreAsync(entry.Path);

        Assert.Equal((RemovedKinds.Task, "nightly", false), (entry.Kind, entry.Name, entry.Taken));
        Assert.True(taken.Taken);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        var task = (await GetAsync<TaskList>(ApiV1.Tasks)).Items.Single();
        Assert.Equal(("nightly", TaskStatuses.Held), (task.Name, task.Status));
    }

    [Fact]
    public async Task An_agent_and_a_document_are_restored_through_the_change_history()
    {
        using var agent = await _host.Client.PostAsJsonAsync(ApiV1.Agents, new DefinitionChange("work:writer", "Writes."), Cancellation);
        using var document = await _host.Client.PostAsJsonAsync(ApiV1.KnowledgeDocument("career/cv"), new KnowledgeChange("History.", "Ten years."), Cancellation);
        using var gone = await _host.Client.DeleteAsync(ApiV1.Agent("work:writer"), Cancellation);
        using var retired = await _host.Client.DeleteAsync(ApiV1.KnowledgeDocument("career/cv"), Cancellation);

        var listed = (await ListAsync()).Items;

        Assert.Equal(
            [(RemovedKinds.Agent, "writer", "work"), (RemovedKinds.Knowledge, "career/cv", (string?)null)],
            listed.Select(entry => (entry.Kind, entry.Name, entry.Space)).OrderBy(entry => entry.Kind));
        foreach (var entry in listed)
        {
            using var restored = await RestoreAsync(entry.Path);
            Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        }

        Assert.True(File.Exists(Full("spaces/work/agents/writer/AGENT.md")));
        Assert.True(File.Exists(Full("knowledge/career/cv.md")));
        Assert.Empty((await ListAsync()).Items);
        // The removals show as undone, and what undid them is listed.
        var changes = (await GetAsync<ChangeList>(ApiV1.Changes)).Items;
        Assert.Equal(2, changes.Count(change => change.UndoneAt is not null));
        Assert.Equal(2, changes.Count(change => change.UndoesId is not null));
    }

    // One undo can move a file aside and, with it, move another aside or put an edit back.
    [Theory]
    [InlineData("ALSO.md", null)]
    [InlineData("USER.md", "before")]
    public async Task Restoring_one_of_what_an_undo_moved_aside_leaves_the_rest(string other, string? before)
    {
        var log = new ChangeLog(_host.Paths, new Database(_host.Paths.DatabaseFile), TimeProvider.System);
        if (before is not null)
        {
            Put(other, before);
        }

        log.Make(
            () => new HomeChange(
                ChangeKinds.Memory, null, "Made", "",
                new ChangeDetail([], [new FileEdit("MADE.md", null, "made"), new FileEdit(other, before, "after")])),
            default);
        var made = (await GetAsync<ChangeList>(ApiV1.Changes)).Items.Single().Id;
        using var undone = await _host.Client.PostAsync(ApiV1.ChangeUndoOf(made), null, Cancellation);
        var entry = (await ListAsync()).Items.Single(entry => entry.Name == "MADE.md");

        using var restored = await RestoreAsync(entry.Path);

        Assert.Equal((HttpStatusCode.OK, RemovedKinds.Other, true), (restored.StatusCode, entry.Kind, entry.CanRestore));
        Assert.Equal("made", File.ReadAllText(Full("MADE.md")));
        Assert.Equal(before, File.Exists(Full(other)) ? File.ReadAllText(Full(other)) : null);
    }

    [Fact]
    public async Task A_custom_tool_that_is_removed_is_moved_aside_and_asks_again_once_restored()
    {
        Put("tools/say/TOOL.md", "---\nname: say\ndescription: Says.\ncommand: [say]\n---\n");
        var trusted = new TrustedTools(new Database(_host.Paths.DatabaseFile), TimeProvider.System);
        trusted.Trust(null, "say", "abc");

        using var removed = await _host.Client.DeleteAsync(ApiV1.Tool("say"), Cancellation);
        var entry = Assert.Single((await ListAsync()).Items);

        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Null(trusted.Find(null, "say"));
        Assert.Equal((RemovedKinds.Tool, "say", false), (entry.Kind, entry.Name, entry.Guessed));
        Assert.True(File.Exists(Full($"{entry.Path}/TOOL.md")));

        // Trust that was left behind, as by a folder that was taken away by hand.
        trusted.Trust(null, "say", "abc");
        using var restored = await RestoreAsync(entry.Path);

        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        Assert.True(File.Exists(Full("tools/say/TOOL.md")));
        Assert.Null(trusted.Find(null, "say"));
    }

    [Fact]
    public async Task A_tool_of_a_space_that_is_gone_is_not_restored_into_it()
    {
        Put("spaces/work/tools/say/TOOL.md", "---\nname: say\ndescription: Says.\ncommand: [say]\n---\n");
        using var removed = await _host.Client.DeleteAsync($"{ApiV1.Tool("say")}?space=work", Cancellation);
        var entry = Assert.Single((await ListAsync()).Items);
        Directory.Delete(Full("spaces/work"), recursive: true);

        using var refused = await RestoreAsync(entry.Path);

        Assert.Equal((RemovedKinds.Tool, "work"), (entry.Kind, entry.Space));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.False(Directory.Exists(Full("spaces/work")));
    }

    [Fact]
    public async Task What_was_removed_before_it_was_recorded_goes_back_outside_every_space()
    {
        Put("removed/20261201-100000-task-work-brief.md", "---\nname: work-brief\ntitle: Brief\n---\nDo.");
        Put("removed/20261201-100000-tool-work-say/TOOL.md", "---\nname: say\ndescription: Says.\ncommand: [say]\n---\n");
        Put("files/removed/old-20261201-100000.txt", "old");
        Put("knowledge/removed/career/cv-20261201-100000.md", "---\ndescription: x\n---\ny");
        Put("removed/odd.bin", "?");

        var listed = (await ListAsync()).Items.ToDictionary(entry => entry.Name);

        Assert.Equal(
            [("odd.bin", RemovedKinds.Other, false, false), ("old.txt", RemovedKinds.File, true, true), ("say", RemovedKinds.Tool, true, true), ("work-brief", RemovedKinds.Task, true, true)],
            listed.Values.Where(entry => entry.Kind != RemovedKinds.Knowledge).Select(entry => (entry.Name, entry.Kind, entry.CanRestore, entry.Guessed)).OrderBy(entry => entry.Name, StringComparer.Ordinal));
        Assert.Equal(RemovedKinds.Knowledge, listed["career/cv"].Kind);
        foreach (var name in new[] { "old.txt", "say", "work-brief", "career/cv" })
        {
            using var restored = await RestoreAsync(listed[name].Path);
            Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        }

        Assert.True(File.Exists(Full("tasks/work-brief.md")));
        Assert.True(File.Exists(Full("tools/say/TOOL.md")));
        Assert.True(File.Exists(Full("files/old.txt")));
        Assert.True(File.Exists(Full("knowledge/career/cv.md")));
        using var unknown = await RestoreAsync(listed["odd.bin"].Path);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task Deleting_takes_only_what_is_listed_and_deleting_all_takes_the_rest()
    {
        Put("files/kept.txt", "kept");
        Put("files/gone.txt", "gone");
        var files = (await GetAsync<AgentFileList>(ApiV1.Files)).Items.ToDictionary(file => file.Name);
        using var removed = await _host.Client.DeleteAsync(ApiV1.FileOf(files["gone.txt"].Id), Cancellation);
        Put("removed/20261201-100000-agent-old/AGENT.md", "x");
        Put("removed/20261201-100000-task-old.md", "x");
        var listed = (await ListAsync()).Items;
        var file = listed.Single(entry => entry.Kind == RemovedKinds.File);

        foreach (var outside in new[] { "files/kept.txt", "tasks", "../x", "removed", "" })
        {
            using var refused = await _host.Client.DeleteAsync($"{ApiV1.Removed}?path={Uri.EscapeDataString(outside)}", Cancellation);
            using var notRestored = await RestoreAsync(outside);
            Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (refused.StatusCode, notRestored.StatusCode));
        }

        using var bare = await _host.Client.DeleteAsync(ApiV1.Removed, Cancellation);
        using var one = await _host.Client.DeleteAsync($"{ApiV1.Removed}?path={Uri.EscapeDataString(file.Path)}", Cancellation);
        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.OK), (bare.StatusCode, one.StatusCode));
        Assert.False(File.Exists(Full(file.Path)));
        Assert.Empty((await GetAsync<AgentFileList>($"{ApiV1.Files}?state=removed")).Items);
        Assert.True(File.Exists(Full("files/kept.txt")));

        var shown = (await ListAsync()).Items.Select(entry => entry.Path).ToList();
        // Moved aside after the list was read, so nobody was asked about it.
        Put("removed/20261202-100000-task-later.md", "x");
        using var unnamed = await _host.Client.PostAsJsonAsync(ApiV1.RemovedDeleteRoute, new { }, Cancellation);
        using var all = await DeleteAllAsync([.. shown, "files/kept.txt", "../x"]);

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.OK, 2), (unnamed.StatusCode, all.StatusCode, shown.Count));
        Assert.Equal("removed/20261202-100000-task-later.md", Assert.Single((await ListAsync()).Items).Path);
        Assert.True(File.Exists(Full("files/kept.txt")));
    }

    [Fact]
    public async Task A_link_among_what_was_removed_is_neither_listed_nor_deleted_through()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs more rights on Windows.");
        Put("files/kept.txt", "kept");
        Directory.CreateDirectory(Full("removed"));
        Directory.CreateSymbolicLink(Full("removed/20261201-100000-task-linked"), Full("files"));

        var listed = (await ListAsync()).Items;
        using var all = await DeleteAllAsync(["removed/20261201-100000-task-linked"]);

        Assert.Empty(listed);
        Assert.Equal("kept", File.ReadAllText(Full("files/kept.txt")));
    }

    private string Full(string relative) => Path.Combine(_host.Paths.Home, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Put(string relative, string text)
    {
        var path = Full(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private Task<RemovedList> ListAsync() => GetAsync<RemovedList>(ApiV1.Removed);

    private async Task<T> GetAsync<T>(string route) => (await _host.Client.GetFromJsonAsync<T>(route, Cancellation))!;

    private Task<HttpResponseMessage> DeleteAllAsync(IReadOnlyList<string> paths) =>
        _host.Client.PostAsJsonAsync(ApiV1.RemovedDeleteRoute, new DeleteRemovedRequest(paths), Cancellation);

    private Task<HttpResponseMessage> RestoreAsync(string path) =>
        _host.Client.PostAsJsonAsync(ApiV1.RemovedRestoreRoute, new RestoreRemovedRequest(path), Cancellation);
}
