using System.Net.Http.Json;
using Enkidu.Contracts;
using Enkidu.Core.Changes;
using Enkidu.Core.Knowledge;
using Enkidu.Core.Learning;
using Enkidu.Core.Storage;
using Enkidu.Core.Team;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class KnowledgeGuidanceApiTests : IAsyncLifetime
{
    private const string Guidance = "you may suggest one lasting fact as a document";

    private readonly ApiTestHost _host = new();
    private readonly ListedModel _model = new(ListedModel.Says("Done."));

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync()
    {
        await _host.StartAsync(_model);
        var file = Path.Combine(_host.Paths.KnowledgeDirectory, "career", $"cv.md");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "---\ndescription: Work history.\n---\nTen years.");
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task A_person_chatting_is_told_when_to_save_what_it_learns()
    {
        using var created = await _host.Client.PostAsJsonAsync(ApiV1.Conversations, new CreateConversationRequest(SpaceId: null), Cancellation);
        var chat = (await created.Content.ReadFromJsonAsync<Conversation>(Cancellation))!;
        using var stream = await _host.FollowAsync(chat.Id);

        using var posted = await _host.Client.PostAsJsonAsync(ApiV1.Messages(chat.Id), new PostMessageRequest("hello"), Cancellation);
        await stream.UntilAsync(EventTypes.TurnCompleted);

        var prompt = Assert.Single(_model.Requests).SystemPrompt!;
        Assert.Contains("# Knowledge", prompt);
        Assert.Contains(Guidance, prompt);
        Assert.Contains("# Learning", prompt);
    }

    [Fact]
    public async Task A_chat_is_told_what_is_in_learning_md_and_nothing_of_what_was_never_approved()
    {
        File.WriteAllText(_host.Paths.LearningFile, "# What to learn\n\nNever suggest anything about my health.\n");
        using (var database = new Database(_host.Paths.DatabaseFile))
        {
            var changes = new ChangeLog(_host.Paths, database, TimeProvider.System);
            var suggestions = new Suggestions(
                database, _host.Paths, changes, new TeamEditor(_host.Paths, ["read_file"], TimeProvider.System, changes),
                new KnowledgeEditor(_host.Paths, TimeProvider.System, changes), TimeProvider.System);
            suggestions.Add(new("memory", "add", "user", Text: "Likes tea."), "Likes tea", "Said so.", null, default);
            var turnedDown = suggestions.Add(new("memory", "add", "user", Text: "Likes tabs."), "Likes tabs", "Said so.", null, default);
            suggestions.Reject(turnedDown.Id, "Not true");
        }

        using var created = await _host.Client.PostAsJsonAsync(ApiV1.Conversations, new CreateConversationRequest(SpaceId: null), Cancellation);
        var chat = (await created.Content.ReadFromJsonAsync<Conversation>(Cancellation))!;
        using var stream = await _host.FollowAsync(chat.Id);
        using var posted = await _host.Client.PostAsJsonAsync(ApiV1.Messages(chat.Id), new PostMessageRequest("hello"), Cancellation);
        await stream.UntilAsync(EventTypes.TurnCompleted);

        var prompt = Assert.Single(_model.Requests).SystemPrompt!;
        Assert.Contains("Never suggest anything about my health.", prompt);
        Assert.DoesNotContain("Likes tea", prompt);
        Assert.DoesNotContain("Likes tabs", prompt);
        Assert.DoesNotContain("Not true", prompt);
    }

    [Fact]
    public async Task A_task_run_sees_the_knowledge_but_is_not_told_to_save_to_it()
    {
        Directory.CreateDirectory(_host.Paths.TasksDirectory);
        File.WriteAllText(Path.Combine(_host.Paths.TasksDirectory, "tidy.md"), "---\nname: tidy\ntitle: Tidy up\n---\nSort the downloads folder.");

        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("tidy"), content: null, Cancellation);
        await RunEndedAsync("tidy");

        var request = _model.Requests.First();
        var prompt = request.SystemPrompt!;
        Assert.Contains($"and the model answering is {request.Model}.", prompt);
        Assert.Contains("# Knowledge", prompt);
        Assert.DoesNotContain(Guidance, prompt);
        Assert.DoesNotContain("# Learning", prompt);
    }

    [Fact]
    public async Task A_released_review_has_the_four_tools_of_a_review_and_is_not_told_what_waits()
    {
        WaitingSuggestion("Likes tea");
        using var made = await _host.Client.PostAsync(ApiV1.LearningReview, content: null, Cancellation);
        using var started = await _host.Client.PostAsync(ApiV1.RunTask("learning-review"), content: null, Cancellation);
        await RunEndedAsync("learning-review");

        var request = _model.Requests.First();
        Assert.Equal(["load_skill", "read_chats", "read_knowledge", "suggest"], request.Tools.Select(tool => tool.Name).Order());
        Assert.Contains("# Learning\n\nNothing you suggest changes anything until the user approves it.", request.SystemPrompt);
        Assert.DoesNotContain("Suggest one when the user corrected", request.SystemPrompt);
        Assert.DoesNotContain("Likes tea", request.SystemPrompt);
    }

    private void WaitingSuggestion(string subject)
    {
        using var database = new Database(_host.Paths.DatabaseFile);
        var changes = new ChangeLog(_host.Paths, database, TimeProvider.System);
        var suggestions = new Suggestions(
            database, _host.Paths, changes, new TeamEditor(_host.Paths, ["read_file"], TimeProvider.System, changes),
            new KnowledgeEditor(_host.Paths, TimeProvider.System, changes), TimeProvider.System);
        suggestions.Add(new("memory", "add", "user", Text: $"{subject}."), subject, "Said so.", null, default);
    }

    private async Task RunEndedAsync(string name)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var tasks = (await _host.Client.GetFromJsonAsync<TaskList>(ApiV1.Tasks, Cancellation))!;
            if (tasks.Items.Single(task => task.Name == name).LastRun?.Status == TaskRunStatuses.Completed)
            {
                return;
            }

            await Task.Delay(50, Cancellation);
        }

        throw new TimeoutException($"The run of {name} did not end.");
    }
}
