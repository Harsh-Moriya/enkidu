using System.Net;
using System.Net.Http.Json;
using Enkidu.Contracts;

namespace Enkidu.Api.Tests;

public sealed class SkillApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync() => await _host.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task Without_skills_the_list_is_empty()
    {
        var list = await ListAsync();

        Assert.Empty(list.Items);
        Assert.Empty(list.Problems);
    }

    [Fact]
    public async Task The_skills_are_listed_as_they_are_now_with_the_folders_that_were_left_out()
    {
        Skill("tidy", "---\nname: tidy\ndescription: Tidy up.\n---\nSort the files.");
        Skill("broken", "no front matter");

        var first = await ListAsync();
        Skill("brief", "---\nname: brief\ndescription: Be short.\n---\nUse few words.");
        var second = await ListAsync();

        Assert.Equal([new SkillInfo("tidy", "Tidy up.")], first.Items);
        Assert.Equal("broken", Assert.Single(first.Problems).Folder);
        Assert.Equal(["brief", "tidy"], second.Items.Select(skill => skill.Name));
    }

    [Fact]
    public async Task A_request_without_the_token_is_refused()
    {
        using var anonymous = new HttpClient { BaseAddress = _host.Service.Address };

        using var response = await anonymous.GetAsync(ApiV1.Skills, Cancellation);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private void Skill(string folder, string content)
    {
        var directory = Path.Combine(_host.Paths.SkillsDirectory, folder);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "SKILL.md"), content);
    }

    private async Task<SkillList> ListAsync()
    {
        using var response = await _host.Client.GetAsync(ApiV1.Skills, Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SkillList>(Cancellation))!;
    }
}
