using System.Net;
using System.Net.Http.Json;
using Enkidu.Contracts;
using Enkidu.Core.CustomTools;
using Enkidu.Core.Storage;

namespace Enkidu.Api.Tests;

public sealed class ToolApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync() => await _host.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task Without_custom_tools_the_list_is_empty()
    {
        var list = await ListAsync(ApiV1.Tools);

        Assert.Empty(list.Items);
        Assert.Empty(list.Problems);
    }

    [Fact]
    public async Task Each_tool_says_whether_it_is_trusted_as_it_is_and_a_folder_that_cannot_be_used_is_reported()
    {
        Tool(null, "fresh");
        var trusted = Tool(null, "known");
        var changed = Tool(null, "edited");
        var confined = Tool(null, "caged");
        Trust(null, "known", trusted);
        Trust(null, "caged", confined, TrustedTools.ConfinedMark);
        Trust(null, "edited", changed);
        File.AppendAllText(Path.Combine(changed, "TOOL.md"), "\nMore notes.");
        Directory.CreateDirectory(Path.Combine(_host.Paths.ToolsDirectory, "broken"));
        File.WriteAllText(Path.Combine(_host.Paths.ToolsDirectory, "broken", "TOOL.md"), "no front matter");

        var list = await ListAsync(ApiV1.Tools);

        Assert.Equal(
            ["caged:trusted", "edited:changed", "fresh:new", "known:trusted"],
            list.Items.Select(tool => $"{tool.Name}:{tool.Trust}"));
        Assert.All(
            list.Items,
            tool =>
            {
                Assert.Equal(["KEY_ONE"], tool.Secrets);
                Assert.Equal("A tool.", tool.Description);
            });
        Assert.Equal("broken", Assert.Single(list.Problems).Folder);
    }

    [Fact]
    public async Task A_space_lists_its_own_tools_with_those_that_work_everywhere_and_without_one_every_tool_is_listed()
    {
        Tool(null, "everywhere");
        Tool("work", "inside");
        Tool("garden", "elsewhere");
        Space("work");
        Space("garden");
        var work = (await GetAsync<SpaceList>(ApiV1.Spaces)).Items.Single(space => space.Name == "work");

        var inside = await ListAsync($"{ApiV1.Tools}?spaceId={work.Id}");
        var all = await ListAsync(ApiV1.Tools);

        Assert.Equal(["everywhere:", "inside:work"], inside.Items.Select(tool => $"{tool.Name}:{tool.Space}"));
        Assert.Equal(["elsewhere:garden", "everywhere:", "inside:work"], all.Items.Select(tool => $"{tool.Name}:{tool.Space}").Order());
    }

    [Fact]
    public async Task A_space_that_is_not_there_is_refused_and_a_request_without_the_token_is_refused()
    {
        using var missing = await _host.Client.GetAsync($"{ApiV1.Tools}?spaceId={Guid.NewGuid()}", Cancellation);
        using var anonymous = new HttpClient { BaseAddress = _host.Service.Address };
        using var refused = await anonymous.GetAsync(ApiV1.Tools, Cancellation);

        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }

    private string Tool(string? space, string name)
    {
        var folder = Path.Combine(_host.Paths.ToolsDirectoryOf(space), name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(
            Path.Combine(folder, "TOOL.md"),
            $"---\nname: {name}\ndescription: A tool.\ncommand: [python, run.py]\nsecrets: [KEY_ONE]\n---\nNotes.");
        return folder;
    }

    private void Trust(string? space, string name, string folder, string mark = "")
    {
        using var database = new Database(_host.Paths.DatabaseFile);
        new TrustedTools(database, TimeProvider.System).Trust(space, name, ToolFolder.Read(folder).Folder!.Hash + mark);
    }

    private void Space(string name)
    {
        var directory = Path.Combine(_host.Paths.SpacesDirectory, name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "SPACE.md"), $"---\nname: {name}\ndescription: Test space.\n---\n");
    }

    private async Task<T> GetAsync<T>(string address)
    {
        using var response = await _host.Client.GetAsync(address, Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>(Cancellation))!;
    }

    private Task<CustomToolList> ListAsync(string address) => GetAsync<CustomToolList>(address);
}
