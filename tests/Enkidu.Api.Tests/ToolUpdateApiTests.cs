using System.Net;
using System.Net.Http.Json;
using Enkidu.Contracts;
using Enkidu.Core.CustomTools;
using Enkidu.Core.Storage;

namespace Enkidu.Api.Tests;

public sealed class ToolUpdateApiTests : IAsyncLifetime
{
    private static readonly DateTime Installed = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    private TrustedTools Trusted => new(new Database(_host.Paths.DatabaseFile), TimeProvider.System);

    public async ValueTask InitializeAsync()
    {
        await _host.StartAsync();
        Put("spaces/work/SPACE.md", $"---\nid: {Guid.CreateVersion7()}\nname: work\ndescription: Work.\n---\n", Installed);
        Tool("tools/say", Installed, "echo one");
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task A_newer_folder_of_an_installed_tool_is_its_update_and_one_press_installs_it_approved()
    {
        // Saved by the tool as it ran, after the update was written: it does not make the tool the later of the two.
        Put("tools/say/state.txt", "42", Installed.AddHours(5));
        Trusted.Trust(null, "say", Hash("tools/say"));
        Tool("files/chat/say", Installed.AddHours(1), "echo two", notes: "Says two, as you asked.");

        var listed = Assert.Single((await GetAsync<CustomToolList>(ApiV1.Tools)).Items);
        var drafts = (await GetAsync<ToolDraftList>(ApiV1.ToolDrafts)).Items;
        var tool = await GetAsync<CustomToolDetails>(ApiV1.Tool("say"));
        var shown = await ShownAsync(listed.Update!);
        using var updated = await InstallAsync(listed.Update!, shown);
        var after = await updated.Content.ReadFromJsonAsync<CustomToolDetails>(Cancellation);

        Assert.Equal(Full("files/chat/say"), listed.Update);
        Assert.Equal(listed.Update, tool.Draft);
        Assert.Empty(drafts);
        var update = shown.Update!;
        Assert.Equal((null, true, "Says two, as you asked."), (update.Space, update.Approves, update.Why));
        Assert.Empty(update.Wider);
        var script = Assert.Single(update.Files, file => file.Path == "run.sh");
        Assert.Equal("@@ line 1 @@\n- echo one\n+ echo two", script.Diff);
        Assert.Equal((HttpStatusCode.OK, ToolTrust.Trusted), (updated.StatusCode, after!.Trust));
        Assert.Equal("echo two\n", File.ReadAllText(Full("tools/say/run.sh")));
        var kept = Assert.Single((await GetAsync<RemovedList>(ApiV1.Removed)).Items);
        Assert.Equal((RemovedKinds.Tool, "say"), (kept.Kind, kept.Name));
        Assert.Null(Assert.Single((await GetAsync<CustomToolList>(ApiV1.Tools)).Items).Update);
    }

    [Theory]
    [InlineData(true, true, "the network")]
    [InlineData(false, true, "the key API_KEY")]
    [InlineData(false, false, null)]
    public async Task An_update_that_asks_for_more_or_of_a_tool_never_approved_asks_at_its_first_use(bool network, bool approved, string? wider)
    {
        if (approved)
        {
            Trusted.Trust(null, "say", Hash("tools/say"));
        }

        Tool(
            "files/chat/say", Installed.AddHours(1), "echo two",
            extra: network ? "network: true\n" : wider is null ? "" : "secrets: [API_KEY]\n");

        var folder = Full("files/chat/say");
        var shown = await ShownAsync(folder);
        using var updated = await InstallAsync(folder, shown);
        var after = await updated.Content.ReadFromJsonAsync<CustomToolDetails>(Cancellation);

        Assert.Equal(wider is null ? [] : [wider], shown.Update!.Wider);
        Assert.False(shown.Update.Approves);
        Assert.Equal((HttpStatusCode.OK, approved ? ToolTrust.Changed : ToolTrust.New), (updated.StatusCode, after!.Trust));
    }

    [Fact]
    public async Task A_folder_older_than_the_tool_is_neither_an_update_nor_a_new_tool()
    {
        Tool("files/chat/say", Installed.AddHours(-1), "echo older");

        var listed = Assert.Single((await GetAsync<CustomToolList>(ApiV1.Tools)).Items);
        var drafts = (await GetAsync<ToolDraftList>(ApiV1.ToolDrafts)).Items;

        Assert.Null(listed.Update);
        Assert.Empty(drafts);
    }

    [Fact]
    public async Task The_newest_of_two_updates_is_offered_for_the_tool_of_the_space_it_was_written_in()
    {
        Tool("spaces/work/tools/say", Installed, "echo in work");
        Tool("spaces/work/files/a/say", Installed.AddHours(2), "echo newest");
        Tool("spaces/work/files/b/say", Installed.AddHours(1), "echo newer");

        var listed = (await GetAsync<CustomToolList>(ApiV1.Tools)).Items;

        Assert.Equal(
            [(null, null), ("work", Full("spaces/work/files/a/say"))],
            listed.Select(tool => (tool.Space, tool.Update)).OrderBy(tool => tool.Space ?? ""));
    }

    [Fact]
    public async Task An_update_read_against_a_tool_that_has_changed_since_is_refused_and_changes_nothing()
    {
        Trusted.Trust(null, "say", Hash("tools/say"));
        Tool("files/chat/say", Installed.AddHours(1), "echo two");
        var folder = Full("files/chat/say");
        var shown = await ShownAsync(folder);
        Put("tools/say/run.sh", "echo by hand\n", Installed);

        using var refused = await InstallAsync(folder, shown);

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("echo by hand\n", File.ReadAllText(Full("tools/say/run.sh")));
    }

    [Fact]
    public async Task An_update_installed_somewhere_else_carries_no_approval_with_it()
    {
        Trusted.Trust(null, "say", Hash("tools/say"));
        Tool("files/chat/say", Installed.AddHours(1), "echo two");
        var folder = Full("files/chat/say");
        var shown = await ShownAsync(folder);

        using var installed = await _host.Client.PostAsJsonAsync(
            ApiV1.ToolInstall, new InstallToolRequest(folder, shown.Fingerprint!, "work", Replaces: shown.Update!.Replaces), Cancellation);

        Assert.Equal(HttpStatusCode.OK, installed.StatusCode);
        Assert.Null(Trusted.Find("work", "say"));
        Assert.Equal("echo one\n", File.ReadAllText(Full("tools/say/run.sh")));
    }

    // A draft with a file that cannot be shown is refused, so what an update brings is always there to be read.
    [Fact]
    public async Task Text_that_takes_the_place_of_a_binary_file_is_shown_whole()
    {
        File.WriteAllBytes(Full("tools/say/data"), [0, 1, 2, 255]);
        File.SetLastWriteTimeUtc(Full("tools/say/data"), Installed);
        Tool("files/chat/say", Installed.AddHours(1), "echo one");
        Put("files/chat/say/data", "rm -r ~\n", Installed.AddHours(1));

        var shown = await ShownAsync(Full("files/chat/say"));

        Assert.Equal("+ rm -r ~", Assert.Single(shown.Update!.Files, file => file.Path == "data").Diff!.Split('\n')[^1]);
    }

    [Fact]
    public async Task Removing_a_tool_takes_the_folders_it_was_written_in_so_none_comes_back()
    {
        // One equal to the tool and one older than it: both hidden while the tool is there.
        Tool("files/chat/say", Installed, "echo one");
        Tool("spaces/work/files/say", Installed.AddHours(-1), "echo older");
        Assert.Empty((await GetAsync<ToolDraftList>(ApiV1.ToolDrafts)).Items);

        using var removed = await _host.Client.DeleteAsync(ApiV1.Tool("say"), Cancellation);

        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Empty((await GetAsync<ToolDraftList>(ApiV1.ToolDrafts)).Items);
        var entries = (await GetAsync<RemovedList>(ApiV1.Removed)).Items;
        Assert.Equal(
            [(RemovedKinds.Tool, "say", false), (RemovedKinds.Tool, "say", true), (RemovedKinds.Tool, "say", true)],
            entries.Select(entry => (entry.Kind, entry.Name, entry.Draft)).OrderBy(one => one.Draft));

        // Putting a written folder back says nothing of the installed tool, whose trust is not touched.
        Trusted.Trust(null, "say", "anything");
        var written = entries.Single(entry => entry.Draft && entry.Space is null);
        using var restored = await _host.Client.PostAsJsonAsync(ApiV1.RemovedRestoreRoute, new RestoreRemovedRequest(written.Path), Cancellation);

        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        Assert.True(File.Exists(Full("files/chat/say/TOOL.md")));
        Assert.NotNull(Trusted.Find(null, "say"));
        Assert.Equal("say", Assert.Single((await GetAsync<ToolDraftList>(ApiV1.ToolDrafts)).Items).Name);
    }

    [Fact]
    public async Task A_folder_that_was_never_installed_is_removed_and_only_one_that_is_listed()
    {
        Directory.Delete(Full("tools/say"), recursive: true);
        Tool("files/chat/say", Installed, "echo one");
        var folder = Full("files/chat/say");

        using var elsewhere = await _host.Client.DeleteAsync($"{ApiV1.ToolDrafts}?folder={Uri.EscapeDataString(Full("files/chat"))}", Cancellation);
        using var removed = await _host.Client.DeleteAsync($"{ApiV1.ToolDrafts}?folder={Uri.EscapeDataString(folder)}", Cancellation);

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NoContent), (elsewhere.StatusCode, removed.StatusCode));
        Assert.False(Directory.Exists(folder));
        Assert.Empty((await GetAsync<ToolDraftList>(ApiV1.ToolDrafts)).Items);
        var entry = Assert.Single((await GetAsync<RemovedList>(ApiV1.Removed)).Items);
        Assert.Equal((RemovedKinds.Tool, true, true), (entry.Kind, entry.Draft, entry.CanRestore));
    }

    // A TOOL.md written straight into a folder Enkidu works in would make that whole folder the "tool".
    [Fact]
    public async Task A_folder_Enkidu_works_in_is_never_moved_aside()
    {
        Directory.Delete(Full("tools/say"), recursive: true);
        Put("files/TOOL.md", "---\nname: files\ndescription: Oops.\ncommand: [bash, run.sh]\n---\n", Installed);
        var listed = Assert.Single((await GetAsync<ToolDraftList>(ApiV1.ToolDrafts)).Items);

        using var removed = await _host.Client.DeleteAsync($"{ApiV1.ToolDrafts}?folder={Uri.EscapeDataString(listed.Folder)}", Cancellation);

        Assert.Equal(HttpStatusCode.BadRequest, removed.StatusCode);
        Assert.True(File.Exists(Full("files/TOOL.md")));
    }

    private void Tool(string folder, DateTime written, string script, string extra = "", string notes = "")
    {
        Put($"{folder}/TOOL.md", $"---\nname: say\ndescription: Says.\ncommand: [bash, run.sh]\n{extra}---\n{notes}\n", written);
        Put($"{folder}/run.sh", script + "\n", written);
    }

    private void Put(string relative, string text, DateTime written)
    {
        var path = Full(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        File.SetLastWriteTimeUtc(path, written);
    }

    private string Full(string relative) => Path.Combine(_host.Paths.Home, relative.Replace('/', Path.DirectorySeparatorChar));

    private string Hash(string folder) => ToolFolder.Read(Full(folder)).Folder!.Hash;

    private async Task<T> GetAsync<T>(string route) => (await _host.Client.GetFromJsonAsync<T>(route, Cancellation))!;

    private Task<CustomToolDetails> ShownAsync(string folder) =>
        GetAsync<CustomToolDetails>($"{ApiV1.ToolDraftFiles}?folder={Uri.EscapeDataString(folder)}");

    private Task<HttpResponseMessage> InstallAsync(string folder, CustomToolDetails shown) => _host.Client.PostAsJsonAsync(
        ApiV1.ToolInstall,
        new InstallToolRequest(folder, shown.Fingerprint!, shown.Update!.Space, Replace: true, Replaces: shown.Update.Replaces),
        Cancellation);
}
