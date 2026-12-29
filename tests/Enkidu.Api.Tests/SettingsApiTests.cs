using System.Net;
using System.Net.Http.Json;
using Enkidu.Contracts;

namespace Enkidu.Api.Tests;

public sealed class SettingsApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    private string Config => File.ReadAllText(_host.Paths.ConfigFile);

    public async ValueTask InitializeAsync() => await _host.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task A_chat_folder_and_a_daily_limit_set_are_used_at_once_and_kept_across_a_restart()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_host.Paths.Home, "the desk")).FullName;
        var before = await GetAsync();

        await PutAsync(ApiV1.ChatFolder, new SetChatFolderRequest(folder));
        var set = await PutAsync(ApiV1.DailyCap, new SetDailyCapRequest(2.5));
        var made = await _host.Client.PostAsync(ApiV1.Conversations, content: null, Cancellation);
        var chat = (await made.Content.ReadFromJsonAsync<Conversation>(Cancellation))!;

        Assert.Equal((null, null, Path.Combine(_host.Paths.FilesDirectory, "chat")), (before.DailyCapUsd, before.ChatFolder, before.StandardChatFolder));
        Assert.Equal((2.5, folder), (set.DailyCapUsd, set.ChatFolder));
        Assert.Equal(folder, chat.WorkingDirectory);

        await _host.StartAsync();
        var kept = await GetAsync();
        await PutAsync(ApiV1.DailyCap, new SetDailyCapRequest(null));
        var cleared = await PutAsync(ApiV1.ChatFolder, new SetChatFolderRequest(" "));

        Assert.Equal((2.5, folder), (kept.DailyCapUsd, kept.ChatFolder));
        Assert.Equal((null, null), (cleared.DailyCapUsd, cleared.ChatFolder));
        Assert.DoesNotContain("the desk", Config);
    }

    [Theory]
    [InlineData("relative/folder", null, "full path")]
    [InlineData("missing", null, "not a folder")]
    [InlineData(null, 0.0, "more than 0")]
    [InlineData(null, -1.0, "more than 0")]
    public async Task A_folder_or_a_limit_that_cannot_be_used_is_refused_and_nothing_changes(string? folder, double? cap, string said)
    {
        var before = Config;
        var asked = folder == "missing" ? Path.Combine(_host.Paths.Home, folder) : folder;

        var response = asked is null
            ? await _host.Client.PutAsJsonAsync(ApiV1.DailyCap, new SetDailyCapRequest(cap), Cancellation)
            : await _host.Client.PutAsJsonAsync(ApiV1.ChatFolder, new SetChatFolderRequest(asked), Cancellation);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(said, await response.Content.ReadAsStringAsync(Cancellation));
        Assert.Equal(before, Config);
    }

    private async Task<ServiceSettings> GetAsync() =>
        (await _host.Client.GetFromJsonAsync<ServiceSettings>(ApiV1.Settings, Cancellation))!;

    private async Task<ServiceSettings> PutAsync<T>(string route, T request)
    {
        var response = await _host.Client.PutAsJsonAsync(route, request, Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ServiceSettings>(Cancellation))!;
    }
}
