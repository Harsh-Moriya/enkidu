using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Storage;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class FileApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task Without_files_the_list_is_empty()
    {
        await _host.StartAsync();

        Assert.Empty((await GetAsync<AgentFileList>(ApiV1.Files)).Items);
    }

    [Fact]
    public async Task A_file_the_agent_writes_and_one_a_command_leaves_are_listed_with_the_chat_that_made_them()
    {
        AllowTools();
        var model = new ListedModel(
            [ListedModel.Calls("1", "write_file", JsonSerializer.Serialize(new { path = "report.md", content = "# Report\n" })), new ReplyEnd("tool_calls", null)],
            [ListedModel.Calls("2", "shell", JsonSerializer.Serialize(new { command = "echo made > made.txt" })), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("Done."));
        await _host.StartAsync(model);
        var space = Space("billing");

        var chat = await ChatAsync(space, "Make the files.");

        var files = await CreditedToAsync(chat, count: 2);
        Assert.Equal(["made.txt", "report.md"], files.Select(file => file.Name));
        Assert.Equal(["spaces/billing/files/made.txt", "spaces/billing/files/report.md"], files.Select(file => file.Path));
        Assert.All(files, file => Assert.Equal(("billing", space), (file.Space, file.SpaceId)));
        Assert.Equal("text/markdown", files[1].MediaType);
        Assert.Equal(["report.md", "made.txt"], (await GetAsync<AgentFileList>($"{ApiV1.Files}?spaceId={space}")).Items.Select(file => file.Name).Order().Reverse());
    }

    [Fact]
    public async Task What_the_user_sent_to_a_chat_is_listed_apart_from_what_was_made_in_it()
    {
        await _host.StartAsync(new ListedModel(ListedModel.Says("Thanks."), ListedModel.Says("Thanks.")));
        var space = Space("billing");
        var (chat, other) = (await CreateAsync(space), await CreateAsync(space));
        var notes = new List<string>();
        foreach (var (to, name) in new[] { (chat, "bill (1).pdf"), (chat, "notes.txt"), (other, "theirs.txt") })
        {
            using var sent = await _host.Client.PostAsync(ApiV1.Upload(to, name), new ByteArrayContent("x"u8.ToArray()), Cancellation);
            notes.Add((await sent.Content.ReadFromJsonAsync<ReceivedFile>(Cancellation))!.Note);
        }

        // One that names what is outside the files folders adds nothing.
        await SayAsync(chat, $"See these.\n\n{notes[0]}\n{notes[1]}\n[Received file: ../../../config.yaml (1 KB)]");
        await SayAsync(other, notes[2]);

        Assert.Equal(["bill (1).pdf", "notes.txt"], (await GetAsync<AgentFileList>($"{ApiV1.Files}?sentTo={chat}")).Items.Select(file => file.Name).Order());
        Assert.Empty((await GetAsync<AgentFileList>($"{ApiV1.Files}?conversationId={chat}")).Items);
        Assert.Empty((await GetAsync<AgentFileList>($"{ApiV1.Files}?sentTo={Guid.CreateVersion7()}")).Items);
    }

    [Fact]
    public async Task The_list_is_read_in_pages_and_can_be_narrowed_to_those_of_no_space_and_of_tasks()
    {
        await _host.StartAsync();
        Space("billing");
        foreach (var name in new[] { "files/a.txt", "files/b.txt", "files/c.txt", "spaces/billing/files/d.txt" })
        {
            Put(name, "x");
        }

        // Two that share a time, which the place read up to has to tell apart.
        await GetAsync<AgentFileList>(ApiV1.Files);
        using (var connection = new Database(_host.Paths.DatabaseFile).Open())
        {
            connection.Execute("UPDATE files SET updated_at = (SELECT MIN(updated_at) FROM files) WHERE name <> 'd.txt'");
        }

        var first = await GetAsync<AgentFileList>($"{ApiV1.Files}?limit=2");
        var second = await GetAsync<AgentFileList>($"{ApiV1.Files}?limit=2&before={first.Next}");

        Assert.Equal((2, 4), (first.Items.Count, first.Total));
        Assert.Equal((2, null, null), (second.Items.Count, second.Next, second.Total));
        Assert.Equal(["a.txt", "b.txt", "c.txt", "d.txt"], first.Items.Concat(second.Items).Select(file => file.Name).Order());
        Assert.Equal(["a.txt", "b.txt", "c.txt"], (await GetAsync<AgentFileList>($"{ApiV1.Files}?noSpace=true")).Items.Select(file => file.Name).Order());
        Assert.Equal((0, 0), await TaskFilesAsync());
        foreach (var query in new[] { "limit=0", "limit=201", "before=here" })
        {
            using var refused = await _host.Client.GetAsync($"{ApiV1.Files}?{query}", Cancellation);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        async Task<(int, int?)> TaskFilesAsync()
        {
            var made = await GetAsync<AgentFileList>($"{ApiV1.Files}?byTask=true&limit=5");
            return (made.Items.Count, made.Total);
        }
    }

    [Fact]
    public async Task A_file_put_in_by_hand_is_listed_and_one_deleted_by_hand_is_missing()
    {
        await _host.StartAsync();
        var kept = Put("files/notes/a.txt", "a");
        var gone = Put("files/notes/b.txt", "b");
        Assert.Equal(2, (await GetAsync<AgentFileList>(ApiV1.Files)).Items.Count);

        File.Delete(gone);
        var all = (await GetAsync<AgentFileList>(ApiV1.Files)).Items;
        var missing = (await GetAsync<AgentFileList>($"{ApiV1.Files}?state={FileStates.Missing}")).Items;

        Assert.Equal([(FileStates.Present, "a.txt"), (FileStates.Missing, "b.txt")], all.OrderBy(file => file.Name).Select(file => (file.State, file.Name)));
        Assert.Equal(["b.txt"], missing.Select(file => file.Name));
        Assert.True(File.Exists(kept));
    }

    [Fact]
    public async Task The_service_looks_at_the_files_folders_when_it_starts()
    {
        await _host.StartAsync();
        await _host.StopAsync();
        Put("files/while-off.txt", "x");

        await _host.StartAsync();

        using var connection = new Database(_host.Paths.DatabaseFile).Open();
        Assert.Equal(["files/while-off.txt"], connection.Query<string>("SELECT path FROM files"));
    }

    [Fact]
    public async Task A_filter_that_is_not_a_state_is_refused_with_the_code()
    {
        await _host.StartAsync();

        using var response = await _host.Client.GetAsync($"{ApiV1.Files}?state=lost", Cancellation);

        Assert.Equal((HttpStatusCode.BadRequest, ErrorCodes.InvalidRequest), (response.StatusCode, await CodeAsync(response)));
    }

    [Fact]
    public async Task A_file_is_returned_by_id_and_an_unknown_id_is_not_found()
    {
        await _host.StartAsync();
        Put("files/a.txt", "a");
        var listed = Assert.Single((await GetAsync<AgentFileList>(ApiV1.Files)).Items);

        var found = await GetAsync<AgentFile>(ApiV1.FileOf(listed.Id));
        using var missing = await _host.Client.GetAsync(ApiV1.FileOf(Guid.NewGuid()), Cancellation);

        Assert.Equal(listed, found);
        Assert.Equal((HttpStatusCode.NotFound, ErrorCodes.NotFound), (missing.StatusCode, await CodeAsync(missing)));
    }

    [Fact]
    public async Task The_content_is_served_with_the_media_type_and_headers_that_keep_a_page_from_running()
    {
        await _host.StartAsync();
        Put("files/page.html", "<script>alert(1)</script>");
        var file = Assert.Single((await GetAsync<AgentFileList>(ApiV1.Files)).Items);

        using var response = await _host.Client.GetAsync(ApiV1.FileContentOf(file.Id), Cancellation);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("<script>alert(1)</script>", await response.Content.ReadAsStringAsync(Cancellation));
        Assert.StartsWith("sandbox;", Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
    }

    [Fact]
    public async Task A_file_that_is_gone_has_no_content()
    {
        await _host.StartAsync();
        var path = Put("files/a.txt", "a");
        var file = Assert.Single((await GetAsync<AgentFileList>(ApiV1.Files)).Items);
        File.Delete(path);
        await GetAsync<AgentFileList>(ApiV1.Files);

        using var response = await _host.Client.GetAsync(ApiV1.FileContentOf(file.Id), Cancellation);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task A_file_is_renamed_moved_and_described_and_a_path_out_of_its_folder_is_refused()
    {
        await _host.StartAsync();
        Put("files/a.txt", "a");
        var file = Assert.Single((await GetAsync<AgentFileList>(ApiV1.Files)).Items);

        var renamed = await PatchAsync(file.Id, new AgentFileChange(Name: "b.txt"));
        var moved = await PatchAsync(file.Id, new AgentFileChange(Path: "deep/c.txt"));
        var described = await PatchAsync(file.Id, new AgentFileChange(Description: "The third one."));
        using var escape = await _host.Client.PatchAsJsonAsync(ApiV1.FileOf(file.Id), new AgentFileChange(Path: "../../escape.txt"), Cancellation);

        Assert.Equal(["files/b.txt", "files/deep/c.txt", "files/deep/c.txt"], [renamed.Path, moved.Path, described.Path]);
        Assert.Equal("The third one.", described.Description);
        Assert.True(File.Exists(Path.Combine(_host.Paths.FilesDirectory, "deep", "c.txt")));
        Assert.Equal((HttpStatusCode.BadRequest, ErrorCodes.InvalidRequest), (escape.StatusCode, await CodeAsync(escape)));
        Assert.False(File.Exists(Path.Combine(_host.Paths.Home, "escape.txt")));
    }

    [Fact]
    public async Task A_move_onto_a_file_that_is_there_is_a_conflict()
    {
        await _host.StartAsync();
        Put("files/a.txt", "a");
        Put("files/b.txt", "b");
        var a = (await GetAsync<AgentFileList>(ApiV1.Files)).Items.Single(file => file.Name == "a.txt");

        using var response = await _host.Client.PatchAsJsonAsync(ApiV1.FileOf(a.Id), new AgentFileChange(Name: "b.txt"), Cancellation);

        Assert.Equal((HttpStatusCode.Conflict, ErrorCodes.AlreadyExists), (response.StatusCode, await CodeAsync(response)));
    }

    [Fact]
    public async Task A_deleted_file_is_moved_into_removed_and_no_longer_listed_or_served()
    {
        await _host.StartAsync();
        var path = Put("files/a.txt", "keep me");
        var file = Assert.Single((await GetAsync<AgentFileList>(ApiV1.Files)).Items);

        using var deleted = await _host.Client.DeleteAsync(ApiV1.FileOf(file.Id), Cancellation);
        var removed = (await deleted.Content.ReadFromJsonAsync<AgentFile>(Cancellation))!;
        using var content = await _host.Client.GetAsync(ApiV1.FileContentOf(file.Id), Cancellation);
        using var again = await _host.Client.DeleteAsync(ApiV1.FileOf(file.Id), Cancellation);

        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.Equal(FileStates.Removed, removed.State);
        Assert.False(File.Exists(path));
        Assert.Equal("keep me", File.ReadAllText(Path.Combine(_host.Paths.Home, removed.Path)));
        Assert.Empty((await GetAsync<AgentFileList>(ApiV1.Files)).Items);
        Assert.Equal(file.Id, Assert.Single((await GetAsync<AgentFileList>($"{ApiV1.Files}?state={FileStates.Removed}")).Items).Id);
        Assert.Equal(HttpStatusCode.NotFound, content.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
    }

    [Fact]
    public async Task A_runs_listing_names_the_files_it_made_and_the_catalog_names_the_task_and_run()
    {
        AllowTools();
        Directory.CreateDirectory(_host.Paths.TasksDirectory);
        File.WriteAllText(Path.Combine(_host.Paths.TasksDirectory, "report.md"), "---\nname: report\ntitle: Report\n---\nWrite the report.");
        await _host.StartAsync(new ListedModel(
            [ListedModel.Calls("1", "write_file", JsonSerializer.Serialize(new { path = "out.md", content = "# Out\n" })), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("Done.")));

        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("report"), content: null, Cancellation);
        var run = await RunEndedAsync("report");

        Assert.Equal(["files/report/out.md"], run.Files);
        var file = Assert.Single((await GetAsync<AgentFileList>($"{ApiV1.Files}?runId={run.Id}")).Items);
        Assert.Equal(("report", run.ConversationId, "Report"), (file.Task, file.ConversationId, file.ConversationTitle));
    }

    [Fact]
    public async Task A_run_that_made_no_file_lists_none()
    {
        Directory.CreateDirectory(_host.Paths.TasksDirectory);
        File.WriteAllText(Path.Combine(_host.Paths.TasksDirectory, "quiet.md"), "---\nname: quiet\ntitle: Quiet\n---\nSay hello.");
        await _host.StartAsync(new ListedModel(ListedModel.Says("Hello.")));

        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("quiet"), content: null, Cancellation);
        var run = await RunEndedAsync("quiet");

        Assert.Empty(run.Files ?? []);
    }

    [Fact]
    public async Task A_request_without_the_token_is_refused()
    {
        await _host.StartAsync();
        using var anonymous = new HttpClient { BaseAddress = _host.Service.Address };

        using var list = await anonymous.GetAsync(ApiV1.Files, Cancellation);
        using var content = await anonymous.GetAsync(ApiV1.FileContentOf(Guid.NewGuid()), Cancellation);

        Assert.Equal([HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized], [list.StatusCode, content.StatusCode]);
    }

    private async Task<TaskRunInfo> RunEndedAsync(string task)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var runs = await GetAsync<TaskRunList>(ApiV1.TaskRuns(task));
            if (runs.Items.FirstOrDefault() is { Status: TaskRunStatuses.Completed } run)
            {
                return run;
            }

            await Task.Delay(50, Cancellation);
        }

        throw new TimeoutException($"The run of {task} did not end.");
    }

    // The tools that make files run without asking, as a person who trusts the agent would have it.
    private void AllowTools()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_host.Paths.PolicyFile)!);
        File.WriteAllText(_host.Paths.PolicyFile, "tools:\n  write_file: allow\n  shell: allow\n");
    }

    private string Put(string relative, string text)
    {
        var path = Path.Combine(_host.Paths.Home, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private Guid Space(string name)
    {
        var id = Guid.CreateVersion7();
        Directory.CreateDirectory(Path.Combine(_host.Paths.SpacesDirectory, name));
        File.WriteAllText(Path.Combine(_host.Paths.SpacesDirectory, name, "SPACE.md"), $"---\nid: {id}\nname: {name}\ndescription: A space.\n---\n");
        return id;
    }

    // A chat in the space, with no folder given, so it works in the space's files folder; ends when its turn does.
    private async Task<Guid> ChatAsync(Guid space, string message)
    {
        var chat = await CreateAsync(space);
        await SayAsync(chat, message);
        return chat;
    }

    private async Task<Guid> CreateAsync(Guid space)
    {
        using var created = await _host.Client.PostAsJsonAsync(ApiV1.Conversations, new CreateConversationRequest(space), Cancellation);
        return (await created.Content.ReadFromJsonAsync<Conversation>(Cancellation))!.Id;
    }

    private async Task SayAsync(Guid chat, string message)
    {
        using var stream = await _host.FollowAsync(chat);
        await _host.PostAsync(chat, message);
        var events = await stream.UntilAsync(EventTypes.TurnCompleted);
        Assert.Equal(TurnStatuses.Completed, ApiTestHost.Data<TurnCompletedData>(events[^1]).Status);
    }

    // The file a command left is credited when the turn's folder is looked at, which is just after the turn's end is announced.
    private async Task<List<AgentFile>> CreditedToAsync(Guid chat, int count)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var files = (await GetAsync<AgentFileList>($"{ApiV1.Files}?conversationId={chat}")).Items.OrderBy(file => file.Name).ToList();
            if (files.Count >= count)
            {
                return files;
            }

            await Task.Delay(25, Cancellation);
        }

        throw new TimeoutException("The files were not credited to the chat.");
    }

    private async Task<T> GetAsync<T>(string url)
    {
        using var response = await _host.Client.GetAsync(url, Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>(Cancellation))!;
    }

    private async Task<AgentFile> PatchAsync(Guid id, AgentFileChange change)
    {
        using var response = await _host.Client.PatchAsJsonAsync(ApiV1.FileOf(id), change, Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AgentFile>(Cancellation))!;
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Cancellation)).RootElement.GetProperty("code").GetString();
}
