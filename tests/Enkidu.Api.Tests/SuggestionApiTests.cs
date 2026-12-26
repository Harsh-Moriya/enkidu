using System.CommandLine;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Enkidu.Cli;
using Enkidu.Contracts;
using Enkidu.Core.Changes;
using Enkidu.Core.Knowledge;
using Enkidu.Core.Learning;
using Enkidu.Core.Storage;
using Enkidu.Core.Team;

namespace Enkidu.Api.Tests;

public sealed class SuggestionApiTests : IAsyncLifetime
{
    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.CreateCustomTimeZone("tokyo", TimeSpan.FromHours(9), "Tokyo", "Tokyo");

    private readonly ApiTestHost _host = new();
    private Database? _database;
    private Suggestions? _suggestions;

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync()
    {
        await _host.StartAsync();
        // The service's own database file: a suggestion is made by an agent's tool, which these tests leave out.
        _database = new Database(_host.Paths.DatabaseFile);
        var changes = new ChangeLog(_host.Paths, _database, TimeProvider.System);
        _suggestions = new Suggestions(
            _database, _host.Paths, changes, new TeamEditor(_host.Paths, ["read_file"], TimeProvider.System, changes),
            new KnowledgeEditor(_host.Paths, TimeProvider.System, changes), TimeProvider.System);
    }

    public async ValueTask DisposeAsync()
    {
        _database?.Dispose();
        await _host.DisposeAsync();
    }

    private ServiceClient Service() => new(new ServiceEndpoint(_host.Service.Address, _host.Token));

    private Guid Suggest(string text, string subject = "Prefers tea") =>
        _suggestions!.Add(new("memory", "add", "user", Text: text), subject, "Said so twice.", null, default).Id;

    [Fact]
    public async Task Without_suggestions_the_list_is_empty_and_a_status_that_is_not_one_is_a_bad_request()
    {
        using var service = Service();
        using var bad = await _host.Client.GetAsync($"{ApiV1.Suggestions}?status=old", Cancellation);

        Assert.Empty((await service.ListSuggestionsAsync(Cancellation)).Items);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.StartsWith("Nothing is waiting.", Assert.Single(SuggestionCommands.Lines([], SuggestionStatuses.Waiting, Tokyo)));
    }

    [Fact]
    public async Task A_suggestion_is_listed_with_its_diff_edited_approved_and_then_recorded_as_a_change()
    {
        using var service = Service();
        var id = Suggest("Prefers tea.");
        var first = (await service.ListSuggestionsAsync(Cancellation)).Items.Single();
        var edited = await service.EditSuggestionAsync(id, new EditSuggestionRequest("Prefers green tea."), Cancellation);

        var stale = await Assert.ThrowsAsync<ServiceException>(() => service.ApproveSuggestionAsync(id, first.Shown!, Cancellation));
        var said = await service.ApproveSuggestionAsync(id, edited.Shown!, Cancellation);

        Assert.Contains("+ - Prefers tea.", first.Diff);
        Assert.Contains("+ - Prefers green tea.", edited.Diff);
        Assert.Contains("It has changed since you saw it", stale.Message);
        Assert.StartsWith("Added to what is known about the user", said);
        Assert.Contains("- Prefers green tea.", File.ReadAllText(_host.Paths.UserFile));
        Assert.Empty((await service.ListSuggestionsAsync(Cancellation)).Items);
        var applied = Assert.Single((await service.ListSuggestionsAsync(Cancellation, SuggestionStatuses.Applied)).Items);
        Assert.Equal(applied.ChangeId, (await service.ListChangesAsync(Cancellation)).Items[0].Id);
    }

    [Fact]
    public async Task The_answers_that_cannot_be_given_say_why_with_a_code()
    {
        var id = Suggest("Prefers tea.");
        using var service = Service();
        var shown = (await service.ListSuggestionsAsync(Cancellation)).Items.Single().Shown!;
        await service.RejectSuggestionAsync(id, "Not true.", Cancellation);

        async Task<(HttpStatusCode, string?)> Post(string path, object body)
        {
            using var response = await _host.Client.PostAsJsonAsync(path, body, Cancellation);
            return (response.StatusCode, (await response.Content.ReadFromJsonAsync<JsonElement>(Cancellation)).GetProperty("code").GetString());
        }

        Assert.Equal((HttpStatusCode.Conflict, "suggestion_decided"), await Post(ApiV1.SuggestionApproveOf(id), new ApproveSuggestionRequest(shown)));
        Assert.Equal((HttpStatusCode.Conflict, "suggestion_decided"), await Post(ApiV1.SuggestionRejectOf(id), new RejectSuggestionRequest()));
        Assert.Equal((HttpStatusCode.NotFound, "not_found"), await Post(ApiV1.SuggestionRejectOf(Guid.NewGuid()), new RejectSuggestionRequest()));
        Assert.Equal((HttpStatusCode.NotFound, "not_found"), await Post(ApiV1.SuggestionApproveOf(Guid.NewGuid()), new ApproveSuggestionRequest("x")));
        using var empty = await _host.Client.PatchAsJsonAsync(ApiV1.SuggestionOf(Guid.NewGuid()), new EditSuggestionRequest("x"), Cancellation);
        Assert.Equal(HttpStatusCode.NotFound, empty.StatusCode);
        var rejected = Assert.Single((await service.ListSuggestionsAsync(Cancellation, SuggestionStatuses.Rejected)).Items);
        Assert.Equal("Not true.", rejected.Note);
        Assert.Contains(SuggestionCommands.Lines([rejected], SuggestionStatuses.Rejected, Tokyo), line => line.EndsWith("You said: Not true."));
    }

    [Fact]
    public async Task One_suggestion_is_shown_by_its_id_with_what_it_would_change_and_a_rejected_one_with_what_was_said()
    {
        var id = Suggest("Prefers tea.");
        using var service = Service();
        var tail = id.ToString("N")[^8..];

        var waiting = await RunAsync("show", tail);
        await service.RejectSuggestionAsync(id, "Not true.", Cancellation);
        var rejected = await RunAsync("show", tail);

        Assert.Equal(0, waiting.ExitCode);
        Assert.Contains("Why: Said so twice.\n", waiting.Output);
        Assert.Contains("+ - Prefers tea.", waiting.Output);
        Assert.EndsWith("You rejected this, and said: Not true.\n", rejected.Output);
        var missing = await Assert.ThrowsAsync<ServiceException>(() => RunAsync("show", "00000000"));
        Assert.Contains("No waiting or rejected suggestion", missing.Message);
    }

    // A rejected one has no diff, so what it would have done is said in words: without them a removal shows as nothing at all.
    [Fact]
    public async Task A_rejected_suggestion_says_what_it_would_have_changed()
    {
        File.WriteAllText(_host.Paths.UserFile, "# About me\n\n- Lives in Pune.\n");
        var added = Suggest("Prefers tea.");
        var removal = _suggestions!.Add(new("memory", "remove", "user", Match: "Lives in Pune"), "Moved away", "Said so twice.", null, default).Id;
        using var service = Service();
        await service.RejectSuggestionAsync(added, note: null, Cancellation);
        await service.RejectSuggestionAsync(removal, note: null, Cancellation);

        var addition = await RunAsync("show", added.ToString());
        var removed = await RunAsync("show", removal.ToString());

        Assert.Contains("\nIt would have: add memory user\nPrefers tea.\n\nYou rejected this.\n", addition.Output);
        Assert.Contains("\nIt would have: remove memory user\nThe line with: Lives in Pune\n\nYou rejected this.\n", removed.Output);
    }

    private async Task<(string Output, int ExitCode)> RunAsync(params string[] arguments)
    {
        var installation = new Installation(
            () => new ServiceEndpoint(_host.Service.Address, _host.Token), new Dictionary<string, string>(), "logs");
        var output = new StringWriter { NewLine = "\n" };
        var exitCode = await new RootCommand { SuggestionCommands.Create(installation, () => output) }
            .Parse(["suggestions", .. arguments])
            .InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false, Error = TextWriter.Null }, Cancellation);
        return (output.ToString(), exitCode);
    }

    [Fact]
    public async Task The_terminal_text_of_a_suggestion_is_cleared_of_what_would_steer_the_terminal()
    {
        Suggest("Prefers tea.", "Prefers \u001b[31mtea\u001b[0m");
        using var service = Service();
        var item = (await service.ListSuggestionsAsync(Cancellation)).Items.Single();

        var lines = SuggestionCommands.Lines([item], SuggestionStatuses.Waiting, Tokyo).Concat(SuggestionCommands.Details(item, Tokyo));

        Assert.All(lines, line => Assert.DoesNotContain('\u001b', line));
        Assert.Contains(lines, line => line.Contains("Prefers"));
        Assert.Contains(lines, line => line.StartsWith("Why: Said so twice."));
    }

    [Fact]
    public async Task The_review_is_made_as_a_held_weekly_task_for_the_chats_in_no_space_and_once_only()
    {
        using var service = Service();

        var made = await service.CreateLearningReviewAsync(Cancellation);
        var again = await Assert.ThrowsAsync<ServiceException>(() => service.CreateLearningReviewAsync(Cancellation));
        using var anonymous = new HttpClient { BaseAddress = _host.Service.Address };
        using var refused = await anonymous.PostAsync(ApiV1.LearningReview, content: null, Cancellation);

        var task = Assert.Single((await _host.Client.GetFromJsonAsync<TaskList>(ApiV1.Tasks, Cancellation))!.Items);
        Assert.StartsWith("Created the task learning-review", made);
        Assert.Contains("There is already a task at tasks/learning-review.md", again.Message);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal(("learning-review", TaskStatuses.Held, TaskKinds.Recurring, "0 8 * * 1", "skip", 2d, null), (task.Name, task.Status, task.Kind, task.Cron, task.CatchUp, task.CapUsd, task.Space));
        Assert.Contains("read_chats", task.Prompt);
        Assert.Contains("that are in no space", task.Prompt);
    }

    [Fact]
    public async Task The_review_of_a_space_is_a_task_of_that_space_and_an_unknown_space_is_refused()
    {
        var space = Guid.NewGuid();
        Directory.CreateDirectory(Path.Combine(_host.Paths.SpacesDirectory, "hunt"));
        File.WriteAllText(Path.Combine(_host.Paths.SpacesDirectory, "hunt", "SPACE.md"), $"---\nid: {space}\nname: hunt\ndescription: Job hunt.\n---\n");

        using var created = await _host.Client.PostAsync($"{ApiV1.LearningReview}?spaceId={space}", content: null, Cancellation);
        using var unknown = await _host.Client.PostAsync($"{ApiV1.LearningReview}?spaceId={Guid.NewGuid()}", content: null, Cancellation);

        var task = Assert.Single((await _host.Client.GetFromJsonAsync<TaskList>(ApiV1.Tasks, Cancellation))!.Items);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Equal(("hunt:learning-review", "hunt", TaskStatuses.Held), (task.Name, task.Space, task.Status));
        Assert.Contains("of the space hunt", task.Prompt);
    }
}
