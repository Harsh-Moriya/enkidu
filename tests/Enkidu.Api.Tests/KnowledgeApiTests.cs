using System.Net;
using System.Net.Http.Json;
using Enkidu.Cli;
using Enkidu.Contracts;

namespace Enkidu.Api.Tests;

public sealed class KnowledgeApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync() => await _host.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task Without_knowledge_the_list_is_empty()
    {
        var list = await GetAsync<KnowledgeList>(ApiV1.Knowledge);

        Assert.Empty(list.Items);
        Assert.Empty(list.Problems);
    }

    [Fact]
    public async Task The_documents_are_listed_as_they_are_now_with_the_files_that_were_left_out()
    {
        Document("career/cv", "---\ndescription: Work history.\nupdated: 2026-12-01\n---\nTen years.");
        Document("broken", "no front matter");

        var first = await GetAsync<KnowledgeList>(ApiV1.Knowledge);
        Document("visa", "---\ndescription: Visa notes.\n---\nPending.");
        var second = await GetAsync<KnowledgeList>(ApiV1.Knowledge);

        Assert.Equal([new KnowledgeInfo("career/cv", "Work history.", "2026-12-01", 10, Oversized: false)], first.Items);
        Assert.Equal("broken", Assert.Single(first.Problems).Path);
        Assert.Equal(["career/cv", "visa"], second.Items.Select(document => document.Path));
    }

    [Fact]
    public async Task A_document_is_returned_with_its_text_and_a_missing_one_is_not_found()
    {
        Document("career/cv", "---\ndescription: Work history.\n---\nTen years.");

        var found = await GetAsync<KnowledgeText>(ApiV1.KnowledgeDocument("career/cv"));
        using var missing = await _host.Client.GetAsync(ApiV1.KnowledgeDocument("career/none"), Cancellation);

        Assert.Equal(("career/cv", "Ten years."), (found.Info.Path, found.Text));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task A_space_adds_its_documents_and_an_unknown_space_is_refused()
    {
        var space = Guid.NewGuid();
        Directory.CreateDirectory(Path.Combine(_host.Paths.SpacesDirectory, "hunt"));
        File.WriteAllText(
            Path.Combine(_host.Paths.SpacesDirectory, "hunt", "SPACE.md"),
            $"---\nid: {space}\nname: hunt\ndescription: Job hunt.\n---\n");
        Document("targets", "---\ndescription: Companies.\n---\nList.", "hunt");

        var outside = await GetAsync<KnowledgeList>(ApiV1.Knowledge);
        var inside = await GetAsync<KnowledgeList>($"{ApiV1.Knowledge}?spaceId={space}");
        var document = await GetAsync<KnowledgeText>($"{ApiV1.KnowledgeDocument("targets")}?spaceId={space}");
        using var unknown = await _host.Client.GetAsync($"{ApiV1.Knowledge}?spaceId={Guid.NewGuid()}", Cancellation);

        Assert.Empty(outside.Items);
        Assert.Equal([("targets", "hunt")], inside.Items.Select(item => (item.Path, item.Space)));
        Assert.Equal("List.", document.Text);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task A_request_without_the_token_is_refused()
    {
        using var anonymous = new HttpClient { BaseAddress = _host.Service.Address };

        using var list = await anonymous.GetAsync(ApiV1.Knowledge, Cancellation);
        using var document = await anonymous.GetAsync(ApiV1.KnowledgeDocument("career/cv"), Cancellation);

        Assert.Equal([HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized], [list.StatusCode, document.StatusCode]);
    }

    [Fact]
    public async Task The_client_lists_and_shows_documents_and_says_so_when_one_is_missing()
    {
        Document("career/cv", "---\ndescription: Work history.\n---\nTen years.");
        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));

        var list = await service.ListKnowledgeAsync(Cancellation);
        var document = await service.GetKnowledgeAsync("career/cv", Cancellation);
        var missing = await Assert.ThrowsAsync<ServiceException>(() => service.GetKnowledgeAsync("career/none", Cancellation));

        Assert.Equal(["career/cv"], list.Items.Select(item => item.Path));
        Assert.Equal("Ten years.", document.Text);
        Assert.Contains("There is no knowledge document career/none.", missing.Message);
    }

    [Fact]
    public void The_listing_marks_a_long_document_names_a_spaces_documents_and_clears_what_would_steer_the_terminal()
    {
        var list = new KnowledgeList(
            [
                new KnowledgeInfo("career/cv", "Work\u001b[2J history.", "", 5000, Oversized: true),
                new KnowledgeInfo("targets", "Companies.", "2026-12-01", 10, Oversized: false, Space: "hunt"),
            ],
            [new KnowledgeProblem("bad\u001b[1m", "No description.")]);

        Assert.Equal(
            ["career/cv  Work[2J history. (long: 5000 characters)", "hunt:targets  Companies.", "(Left out: bad[1m. No description.)"],
            KnowledgeListing.Lines(list));
        Assert.StartsWith("(There is no knowledge.", Assert.Single(KnowledgeListing.Lines(new KnowledgeList([], []))));
    }

    [Fact]
    public async Task A_document_is_made_changed_moved_and_retired_and_each_answer_says_what_was_done()
    {
        using var created = await _host.Client.PostAsJsonAsync(ApiV1.KnowledgeDocument("career/cv"), new KnowledgeChange("Work history.", "Ten years."), Cancellation);
        using var changed = await _host.Client.PatchAsJsonAsync(ApiV1.KnowledgeDocument("career/cv"), new KnowledgeChange(Text: "Twelve years."), Cancellation);
        var afterChange = await GetAsync<KnowledgeText>(ApiV1.KnowledgeDocument("career/cv"));
        using var moved = await _host.Client.PatchAsJsonAsync(ApiV1.KnowledgeDocument("career/cv"), new KnowledgeChange(To: "career/resume"), Cancellation);
        var afterMove = await GetAsync<KnowledgeList>(ApiV1.Knowledge);
        using var retired = await _host.Client.DeleteAsync(ApiV1.KnowledgeDocument("career/resume"), Cancellation);
        var afterRetire = await GetAsync<KnowledgeList>(ApiV1.Knowledge);

        Assert.Equal(
            [HttpStatusCode.Created, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK],
            [created.StatusCode, changed.StatusCode, moved.StatusCode, retired.StatusCode]);
        Assert.StartsWith("Added the document career/cv", (await created.Content.ReadFromJsonAsync<DefinitionResult>(Cancellation))!.Message);
        Assert.Equal(("Twelve years.", "Work history."), (afterChange.Text, afterChange.Info.Description));
        Assert.Equal(["career/resume"], afterMove.Items.Select(item => item.Path));
        Assert.Empty(afterRetire.Items);
        Assert.Single(Directory.GetFiles(Path.Combine(_host.Paths.KnowledgeDirectory, "removed", "career")));
    }

    [Theory]
    [InlineData("POST", "note", """{"description":"d","text":"t"}""", HttpStatusCode.Conflict)]
    [InlineData("POST", "Bad Name", """{"description":"d","text":"t"}""", HttpStatusCode.BadRequest)]
    [InlineData("POST", "other", """{"description":"d"}""", HttpStatusCode.BadRequest)]
    [InlineData("PATCH", "note", """{"description":"d"}""", HttpStatusCode.BadRequest)]
    [InlineData("PATCH", "note", """{"text":"new","to":"elsewhere"}""", HttpStatusCode.BadRequest)]
    [InlineData("PATCH", "none", """{"text":"new"}""", HttpStatusCode.NotFound)]
    [InlineData("PATCH", "note", """{"to":"note"}""", HttpStatusCode.BadRequest)]
    [InlineData("DELETE", "none", "", HttpStatusCode.NotFound)]
    public async Task A_change_that_cannot_be_made_is_refused_with_its_reason_and_the_document_is_left_as_it_was(
        string method, string path, string body, HttpStatusCode expected)
    {
        Document("note", "---\ndescription: d\n---\nText.");
        using var request = new HttpRequestMessage(new HttpMethod(method), ApiV1.KnowledgeDocument(path));
        if (body.Length > 0)
        {
            request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        }

        using var response = await _host.Client.SendAsync(request, Cancellation);

        Assert.Equal(expected, response.StatusCode);
        Assert.Contains("\"detail\"", await response.Content.ReadAsStringAsync(Cancellation));
        Assert.Equal(["note"], (await GetAsync<KnowledgeList>(ApiV1.Knowledge)).Items.Select(item => item.Path));
        Assert.Equal("Text.", (await GetAsync<KnowledgeText>(ApiV1.KnowledgeDocument("note"))).Text);
    }

    [Fact]
    public async Task A_space_is_written_to_by_its_id_and_an_unknown_space_is_refused_for_every_write()
    {
        var space = Guid.NewGuid();
        Directory.CreateDirectory(Path.Combine(_host.Paths.SpacesDirectory, "hunt"));
        File.WriteAllText(Path.Combine(_host.Paths.SpacesDirectory, "hunt", "SPACE.md"), $"---\nid: {space}\nname: hunt\ndescription: Job hunt.\n---\n");

        using var created = await _host.Client.PostAsJsonAsync($"{ApiV1.KnowledgeDocument("targets")}?spaceId={space}", new KnowledgeChange("Companies.", "Acme."), Cancellation);
        var unknown = Guid.NewGuid();
        using var post = await _host.Client.PostAsJsonAsync($"{ApiV1.KnowledgeDocument("x")}?spaceId={unknown}", new KnowledgeChange("d", "t"), Cancellation);
        using var patch = await _host.Client.PatchAsJsonAsync($"{ApiV1.KnowledgeDocument("x")}?spaceId={unknown}", new KnowledgeChange(Text: "t"), Cancellation);
        using var delete = await _host.Client.DeleteAsync($"{ApiV1.KnowledgeDocument("x")}?spaceId={unknown}", Cancellation);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.True(File.Exists(Path.Combine(_host.Paths.SpacesDirectory, "hunt", "knowledge", "targets.md")));
        Assert.Empty((await GetAsync<KnowledgeList>(ApiV1.Knowledge)).Items);
        Assert.Equal([HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest], [post.StatusCode, patch.StatusCode, delete.StatusCode]);
    }

    [Fact]
    public async Task A_write_without_the_token_is_refused_and_writes_nothing()
    {
        Document("note", "---\ndescription: d\n---\nText.");
        using var anonymous = new HttpClient { BaseAddress = _host.Service.Address };

        using var post = await anonymous.PostAsJsonAsync(ApiV1.KnowledgeDocument("new"), new KnowledgeChange("d", "t"), Cancellation);
        using var patch = await anonymous.PatchAsJsonAsync(ApiV1.KnowledgeDocument("note"), new KnowledgeChange(Text: "x"), Cancellation);
        using var delete = await anonymous.DeleteAsync(ApiV1.KnowledgeDocument("note"), Cancellation);

        Assert.Equal([HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized], [post.StatusCode, patch.StatusCode, delete.StatusCode]);
        Assert.Equal(["note"], (await GetAsync<KnowledgeList>(ApiV1.Knowledge)).Items.Select(item => item.Path));
    }

    [Fact]
    public async Task The_client_writes_documents_and_says_why_a_change_was_refused()
    {
        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));

        var added = await service.ChangeKnowledgeAsync(HttpMethod.Post, "career/cv", new KnowledgeChange("Work history.", "Ten years."), Cancellation);
        var again = await Assert.ThrowsAsync<ServiceException>(
            () => service.ChangeKnowledgeAsync(HttpMethod.Post, "career/cv", new KnowledgeChange("Work history.", "Ten years."), Cancellation));
        var retired = await service.ChangeKnowledgeAsync(HttpMethod.Delete, "career/cv", null, Cancellation);

        Assert.StartsWith("Added the document career/cv", added);
        Assert.Contains("There is already a document career/cv", again.Message);
        Assert.StartsWith("Retired the document career/cv", retired);
        Assert.Empty((await service.ListKnowledgeAsync(Cancellation)).Items);
    }

    [Fact]
    public async Task The_librarian_is_made_as_a_held_weekly_task_for_the_knowledge_that_works_everywhere_and_once_only()
    {
        using var created = await _host.Client.PostAsync(ApiV1.KnowledgeLibrarian, content: null, Cancellation);
        using var again = await _host.Client.PostAsync(ApiV1.KnowledgeLibrarian, content: null, Cancellation);

        var task = Assert.Single((await GetAsync<TaskList>(ApiV1.Tasks)).Items);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.StartsWith("Created the task knowledge-librarian", (await created.Content.ReadFromJsonAsync<DefinitionResult>(Cancellation))!.Message);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(("knowledge-librarian", TaskStatuses.Held, TaskKinds.Recurring, "0 9 * * 1", null), (task.Name, task.Status, task.Kind, task.Cron, task.Space));
        Assert.Contains("read_knowledge", task.Prompt);
    }

    [Fact]
    public async Task The_librarian_of_a_space_is_a_task_of_that_space_and_an_unknown_space_is_refused()
    {
        var space = Guid.NewGuid();
        Directory.CreateDirectory(Path.Combine(_host.Paths.SpacesDirectory, "hunt"));
        File.WriteAllText(
            Path.Combine(_host.Paths.SpacesDirectory, "hunt", "SPACE.md"), $"---\nid: {space}\nname: hunt\ndescription: Job hunt.\n---\n");

        using var created = await _host.Client.PostAsync($"{ApiV1.KnowledgeLibrarian}?spaceId={space}", content: null, Cancellation);
        using var unknown = await _host.Client.PostAsync($"{ApiV1.KnowledgeLibrarian}?spaceId={Guid.NewGuid()}", content: null, Cancellation);

        var task = Assert.Single((await GetAsync<TaskList>(ApiV1.Tasks)).Items);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Equal(("hunt:knowledge-librarian", "hunt", TaskStatuses.Held), (task.Name, task.Space, task.Status));
    }

    [Fact]
    public async Task The_librarian_cannot_be_made_without_the_token_and_the_client_says_when_it_is_there_already()
    {
        using var anonymous = new HttpClient { BaseAddress = _host.Service.Address };
        using var refused = await anonymous.PostAsync(ApiV1.KnowledgeLibrarian, content: null, Cancellation);
        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Empty((await GetAsync<TaskList>(ApiV1.Tasks)).Items);
        Assert.StartsWith("Created the task knowledge-librarian", await service.CreateLibrarianAsync(Cancellation));
        var again = await Assert.ThrowsAsync<ServiceException>(() => service.CreateLibrarianAsync(Cancellation));
        Assert.Contains("There is already a task at tasks/knowledge-librarian.md", again.Message);
    }

    private void Document(string path, string content, string? space = null)
    {
        var file = Path.Combine(_host.Paths.KnowledgeDirectoryOf(space), $"{path}.md");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }

    private async Task<T> GetAsync<T>(string address)
    {
        using var response = await _host.Client.GetAsync(address, Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>(Cancellation))!;
    }
}
