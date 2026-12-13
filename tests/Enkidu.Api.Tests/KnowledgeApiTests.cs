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
