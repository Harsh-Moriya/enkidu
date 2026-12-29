using System.Net;
using System.Net.Http.Json;
using Enkidu.Contracts;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class MemoryApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();
    private readonly ListedModel _model = new(ListedModel.Says("Noted."));

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync()
    {
        await _host.StartAsync(_model);
        var space = Directory.CreateDirectory(Path.Combine(_host.Paths.SpacesDirectory, "work")).FullName;
        File.WriteAllText(Path.Combine(space, "SPACE.md"), "---\nname: work\ndescription: Test space.\n---\n");
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task Every_memory_file_is_listed_with_how_much_it_holds()
    {
        File.WriteAllText(_host.Paths.UserFile, "- Short answers\r\n");

        var listed = (await _host.Client.GetFromJsonAsync<MemoryList>(ApiV1.Memory, Cancellation))!;

        var files = listed.Items.Select(file => (file.Target, file.Space, file.Agent)).ToList();
        Assert.Equal(("user", null, null), files[0]);
        Assert.Equal(("instructions", null, null), files[1]);
        Assert.Equal(("learning", null, null), files[2]);
        Assert.Contains(("space", "work", null), files);
        Assert.Contains(("agent", null, "enkidu"), files);
        // A line break counts as one character, as it does for the memory tool.
        Assert.Equal("- Short answers\n".Length, listed.Items[0].Characters);
    }

    [Fact]
    public async Task What_is_saved_reaches_the_next_reply_is_listed_as_a_change_and_can_be_undone()
    {
        File.WriteAllText(_host.Paths.UserFile, "# About you\r\n\r\n");
        var path = ApiV1.MemoryFile + "?target=user";
        var read = (await _host.Client.GetFromJsonAsync<MemoryText>(path, Cancellation))!;

        var saved = await _host.Client.PutAsJsonAsync(path, new SetMemoryRequest("# About you\n\n- Reads on the train", read.Text), Cancellation);
        saved.EnsureSuccessStatusCode();
        var chat = await _host.CreateConversationAsync();
        using var stream = await _host.FollowAsync(chat);
        await _host.PostAsync(chat, "hello");
        await stream.UntilAsync(EventTypes.TurnCompleted);
        var change = Assert.Single((await _host.Client.GetFromJsonAsync<ChangeList>(ApiV1.Changes, Cancellation))!.Items, item => item.Kind == ChangeKinds.Memory);

        Assert.Equal(("# About you\n\n", 6000), (read.Text, read.Limit));
        Assert.Contains("- Reads on the train", _model.Requests.Last().SystemPrompt);
        // The file keeps its own line breaks, and ends with one.
        Assert.Equal("# About you\r\n\r\n- Reads on the train\r\n", File.ReadAllText(_host.Paths.UserFile));

        (await _host.Client.PostAsync(ApiV1.ChangeUndoOf(change.Id), null, Cancellation)).EnsureSuccessStatusCode();
        Assert.Equal("# About you\r\n\r\n", File.ReadAllText(_host.Paths.UserFile));
    }

    [Fact]
    public async Task A_file_changed_since_it_was_read_is_not_written_over()
    {
        var path = ApiV1.MemoryFile + "?target=space&space=work";
        var read = (await _host.Client.GetFromJsonAsync<MemoryText>(path, Cancellation))!;
        File.WriteAllText(_host.Paths.SpaceMemoryFile("work"), "- Saved by an agent meanwhile\n");

        var response = await _host.Client.PutAsJsonAsync(path, new SetMemoryRequest("- Mine", read.Text), Cancellation);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains(ErrorCodes.MemoryChanged, await response.Content.ReadAsStringAsync(Cancellation));
        Assert.Equal("- Saved by an agent meanwhile\n", File.ReadAllText(_host.Paths.SpaceMemoryFile("work")));
    }

    [Fact]
    public async Task More_than_a_memory_may_hold_is_refused_and_so_is_a_file_that_is_not_one_of_them()
    {
        var path = ApiV1.MemoryFile + "?target=agent&agent=enkidu";

        var long_ = await _host.Client.PutAsJsonAsync(path, new SetMemoryRequest(new string('a', 6001), ""), Cancellation);
        var emptied = await _host.Client.PutAsJsonAsync(path, new SetMemoryRequest("", ""), Cancellation);
        var statuses = new List<HttpStatusCode>();
        foreach (var query in new[] { "target=agent&agent=../enkidu", "target=space&space=nowhere", "target=policy", "target=agent" })
        {
            statuses.Add((await _host.Client.GetAsync($"{ApiV1.MemoryFile}?{query}", Cancellation)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.BadRequest, long_.StatusCode);
        Assert.Contains("6000", await long_.Content.ReadAsStringAsync(Cancellation));
        // Nothing to change is no change.
        Assert.Equal(HttpStatusCode.OK, emptied.StatusCode);
        Assert.DoesNotContain((await _host.Client.GetFromJsonAsync<ChangeList>(ApiV1.Changes, Cancellation))!.Items, item => item.Kind == ChangeKinds.Memory);
        Assert.All(statuses, status => Assert.Equal(HttpStatusCode.NotFound, status));
    }
}
