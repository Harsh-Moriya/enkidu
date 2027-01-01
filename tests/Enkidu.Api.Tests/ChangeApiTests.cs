using System.Net;
using System.Net.Http.Json;
using Enkidu.Cli;
using Enkidu.Contracts;

namespace Enkidu.Api.Tests;

public sealed class ChangeApiTests : IAsyncLifetime
{
    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.CreateCustomTimeZone("tokyo", TimeSpan.FromHours(9), "Tokyo", "Tokyo");

    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync() => await _host.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    private ServiceClient Service() => new(new ServiceEndpoint(_host.Service.Address, _host.Token));

    [Fact]
    public async Task Without_changes_the_list_is_empty()
    {
        using var service = Service();

        Assert.Empty((await service.ListChangesAsync(Cancellation)).Items);
        Assert.StartsWith("There are no changes.", Assert.Single(ChangeListing.Lines(new ChangeList([]), Tokyo)));
    }

    [Fact]
    public async Task A_change_made_through_the_api_is_listed_shown_with_its_diff_and_taken_back()
    {
        using var service = Service();
        await service.ChangeKnowledgeAsync(HttpMethod.Post, "career/cv", new KnowledgeChange("Work history.", "Ten years."), Cancellation);
        await service.ChangeKnowledgeAsync(HttpMethod.Patch, "career/cv", new KnowledgeChange(Text: "Twelve years."), Cancellation);

        var listed = await service.ListChangesAsync(Cancellation);
        var update = listed.Items[0];
        var shown = await service.GetChangeAsync(update.Id, Cancellation);

        Assert.Equal(
            ["Changed the document career/cv of the knowledge that works everywhere", "Added the document career/cv to the knowledge that works everywhere"],
            listed.Items.Select(change => change.Summary));
        Assert.All(listed.Items, change => Assert.Equal((ChangeKinds.Knowledge, null, null), (change.Kind, change.SpaceId, change.ConversationId)));
        Assert.Contains("+ Twelve years.", shown.Diff);
        Assert.Contains("- Ten years.", shown.Diff);

        var said = await service.UndoChangeAsync(update.Id, Cancellation);

        Assert.StartsWith("Undid the change", said);
        Assert.Contains("Ten years.", File.ReadAllText(Path.Combine(_host.Paths.KnowledgeDirectory, "career", "cv.md")));
        var after = await service.ListChangesAsync(Cancellation);
        Assert.Equal(3, after.Items.Count);
        Assert.Equal((update.Id, "Undid: " + update.Summary), (after.Items[0].UndoesId, after.Items[0].Summary));
        Assert.NotNull(after.Items.Single(change => change.Id == update.Id).UndoneAt);
    }

    [Fact]
    public async Task The_list_can_be_narrowed_by_kind_and_space_and_cut_short_and_a_bad_filter_is_refused()
    {
        using var service = Service();
        var space = Guid.NewGuid();
        Directory.CreateDirectory(Path.Combine(_host.Paths.SpacesDirectory, "hunt"));
        File.WriteAllText(Path.Combine(_host.Paths.SpacesDirectory, "hunt", "SPACE.md"), $"---\nid: {space}\nname: hunt\ndescription: Job hunt.\n---\n");
        await service.ChangeKnowledgeAsync(HttpMethod.Post, "first", new KnowledgeChange("One.", "Text."), Cancellation);
        await service.ChangeKnowledgeAsync(HttpMethod.Post, "second", new KnowledgeChange("Two.", "Text."), Cancellation, space);

        Assert.Equal(["second"], (await service.ListChangesAsync(Cancellation, spaceId: space)).Items.Select(change => change.Summary.Split(' ')[3]));
        Assert.Equal("hunt", (await service.ListChangesAsync(Cancellation, spaceId: space)).Items.Single().Space);
        Assert.Empty((await service.ListChangesAsync(Cancellation, kind: ChangeKinds.Agent)).Items);
        var newest = await service.ListChangesAsync(Cancellation, limit: 1);
        var older = (await _host.Client.GetFromJsonAsync<ChangeList>($"{ApiV1.Changes}?limit=1&before={newest.Next}", Cancellation))!;
        Assert.Equal(["second", "first"], newest.Items.Concat(older.Items).Select(change => change.Summary.Split(' ')[3]));
        Assert.Null(older.Next);
        foreach (var query in new[] { "?kind=planet", "?limit=0", "?limit=501", "?limit=many", "?before=here" })
        {
            using var response = await _host.Client.GetAsync(ApiV1.Changes + query, Cancellation);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [Fact]
    public async Task An_unknown_change_is_not_found_and_one_that_cannot_be_taken_back_is_a_conflict_with_the_reason()
    {
        using var service = Service();
        await service.ChangeKnowledgeAsync(HttpMethod.Post, "career/cv", new KnowledgeChange("Work history.", "Ten years."), Cancellation);
        var added = (await service.ListChangesAsync(Cancellation)).Items[0].Id;
        await service.ChangeKnowledgeAsync(HttpMethod.Patch, "career/cv", new KnowledgeChange(Text: "Twelve years."), Cancellation);

        using var unknownShown = await _host.Client.GetAsync(ApiV1.ChangeOf(Guid.NewGuid()), Cancellation);
        using var unknownUndone = await _host.Client.PostAsync(ApiV1.ChangeUndoOf(Guid.NewGuid()), content: null, Cancellation);
        using var refused = await _host.Client.PostAsync(ApiV1.ChangeUndoOf(added), content: null, Cancellation);
        var problem = await refused.Content.ReadAsStringAsync(Cancellation);

        Assert.Equal([HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.Conflict], [unknownShown.StatusCode, unknownUndone.StatusCode, refused.StatusCode]);
        Assert.Contains("\"code\":\"undo_refused\"", problem);
        Assert.Contains("has been changed since", problem);
        Assert.Contains("Twelve years.", File.ReadAllText(Path.Combine(_host.Paths.KnowledgeDirectory, "career", "cv.md")));
    }

    [Fact]
    public async Task A_short_id_is_resolved_to_the_one_change_it_ends_and_a_wrong_one_is_refused()
    {
        using var service = Service();
        await service.ChangeKnowledgeAsync(HttpMethod.Post, "career/cv", new KnowledgeChange("Work history.", "Ten years."), Cancellation);
        var change = (await service.ListChangesAsync(Cancellation)).Items.Single();

        Assert.Equal(change.Id, (await ChangeListing.FindAsync(service, ChatListing.ShortId(change.Id), Cancellation)).Id);
        Assert.Equal(change.Id, (await ChangeListing.FindAsync(service, change.Id.ToString(), Cancellation)).Id);
        await Assert.ThrowsAsync<ServiceException>(() => ChangeListing.FindAsync(service, "zzzz", Cancellation));
        await Assert.ThrowsAsync<ServiceException>(() => ChangeListing.FindAsync(service, "0000", Cancellation));
        await Assert.ThrowsAsync<ServiceException>(() => ChangeListing.FindAsync(service, Guid.NewGuid().ToString(), Cancellation));
    }

    [Fact]
    public void A_change_is_listed_with_its_kind_space_chat_and_whether_it_was_taken_back_without_what_would_steer_the_terminal()
    {
        var chat = Guid.Parse("00000000-0000-7000-8000-00000000abcd");
        var id = Guid.Parse("00000000-0000-7000-8000-000000001234");
        var made = new ChangeInfo(id, ChangeKinds.Agent, "Created the agent\u001b[2J work:writer", DateTimeOffset.UnixEpoch, Space: "work", ConversationId: chat, ConversationTitle: "Setting up");
        var undone = made with { Id = Guid.Parse("00000000-0000-7000-8000-000000005678"), Summary = "Changed the agent", Space = null, ConversationId = null, UndoneAt = DateTimeOffset.UnixEpoch };

        var lines = ChangeListing.Lines(new ChangeList([made, undone]), Tokyo).ToList();

        Assert.Equal(
            [
                "00001234  1970-01-01 09:00  agent      Created the agent[2J work:writer  [space work]  [chat: Setting up]",
                "00005678  1970-01-01 09:00  agent      Changed the agent  (undone)",
            ],
            lines);
        var details = ChangeListing.Details(new ChangeText(undone, "a.md:\n+ text"), Tokyo).ToList();
        Assert.Equal(["Changed the agent", $"Id {undone.Id}", "Made 1970-01-01 09:00, agent", "Taken back 1970-01-01 09:00.", "", "a.md:", "+ text"], details);
    }
}
