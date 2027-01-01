using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class CustomToolEditApiTests : IAsyncLifetime
{
    private const string Schema =
        """{"type":"object","properties":{"word":{"type":"string","description":"The \"word\": to say"},"times":{"type":"integer"}},"required":["word"]}""";

    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    private static string Script => OperatingSystem.IsWindows() ? "say.ps1" : "say.sh";

    private static string Body => OperatingSystem.IsWindows() ? "Write-Output 'said by the script'" : "echo 'said by the script'";

    private static string[] Command => OperatingSystem.IsWindows()
        ? ["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Script]
        : ["bash", Script];

    public async ValueTask InitializeAsync()
    {
        await _host.StartAsync(new ListedModel(
            [ListedModel.Calls("1", "say", """{"word":"hello"}"""), new ReplyEnd("tool_calls", null)], ListedModel.Says("done")));
        var space = Directory.CreateDirectory(Path.Combine(_host.Paths.SpacesDirectory, "work")).FullName;
        File.WriteAllText(Path.Combine(space, "SPACE.md"), "---\nname: work\ndescription: Test space.\n---\n");
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task A_tool_saved_from_the_app_reads_back_as_written_and_a_chat_runs_it_once_approved()
    {
        using var saved = await PutAsync("say", new(Form(), Script, Body, Create: true));
        var details = await DetailsAsync(ApiV1.Tool("say"));
        var listed = Assert.Single((await _host.Client.GetFromJsonAsync<CustomToolList>(ApiV1.Tools, Cancellation))!.Items);

        var chat = await _host.CreateConversationAsync();
        using var stream = await _host.FollowAsync(chat);
        await _host.PostAsync(chat, "say it");
        var asked = ApiTestHost.Data<ApprovalRequestedData>(
            (await stream.UntilAsync(EventTypes.ApprovalRequested)).Last());
        await _host.Client.PostAsJsonAsync(ApiV1.Approval(chat, asked.ApprovalId), new AnswerApprovalRequest(ApprovalAnswers.Yes), Cancellation);
        var run = (await stream.UntilAsync(EventTypes.TurnCompleted)).Where(entry => entry.Type == EventTypes.ToolCompleted)
            .Select(ApiTestHost.Data<ToolCompletedData>).Single();

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal((ToolTrust.New, ToolTrust.New), (listed.Trust, details.Trust));
        Assert.Contains("Trust and run the custom tool say?", asked.Summary);
        Assert.Contains("said by the script", run.Content);
        Assert.Null(details.Problem);
        Assert.Equal(("Says a word: \"it\" # loudly", 30), (details.Form!.Description, details.Form.TimeoutSeconds));
        Assert.Equal(Command, details.Form.Command);
        Assert.True(JsonElement.DeepEquals(JsonElement.Parse(Schema), details.Form.Parameters), details.Form.Parameters.ToString());
        Assert.Equal(Body, Assert.Single(details.Files, file => file.Path == Script).Text);
    }

    [Fact]
    public async Task Saving_again_keeps_the_notes_and_the_other_files()
    {
        var folder = Path.Combine(_host.Paths.ToolsDirectory, "say");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "TOOL.md"), "---\nname: say\ndescription: Old.\ncommand: [a]\n---\nKept for people.\n");
        File.WriteAllText(Path.Combine(folder, "data.txt"), "kept");

        using var saved = await PutAsync("say", new(Form(), Script, Body));

        var written = File.ReadAllText(Path.Combine(folder, "TOOL.md"));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.EndsWith("---\nKept for people.\n", written);
        Assert.DoesNotContain("Old.", written);
        Assert.Equal("kept", File.ReadAllText(Path.Combine(folder, "data.txt")));
    }

    [Theory]
    [InlineData("Say", "run.sh", null, HttpStatusCode.BadRequest, "lowercase")]
    [InlineData("shell", "run.sh", null, HttpStatusCode.BadRequest, "Enkidu has itself")]
    [InlineData("fresh", "../run.sh", null, HttpStatusCode.BadRequest, "name of a file")]
    [InlineData("fresh", "TOOL.md", null, HttpStatusCode.BadRequest, "name of a file")]
    [InlineData("fresh", ".hidden", null, HttpStatusCode.BadRequest, "name of a file")]
    [InlineData("fresh", "run.sh", "ENKIDU_TELEGRAM_TOKEN", HttpStatusCode.BadRequest, "cannot be given")]
    [InlineData("taken", "run.sh", null, HttpStatusCode.Conflict, "already")]
    public async Task What_cannot_be_saved_is_refused_and_nothing_is_written(
        string name, string script, string? secret, HttpStatusCode status, string said)
    {
        var taken = Directory.CreateDirectory(Path.Combine(_host.Paths.ToolsDirectory, "taken")).FullName;
        File.WriteAllText(Path.Combine(taken, "TOOL.md"), "as it was");

        using var response = await PutAsync(name, new(Form(secret), script, Body, Create: true));

        Assert.Equal(status, response.StatusCode);
        Assert.Contains(said, await response.Content.ReadAsStringAsync(Cancellation));
        Assert.Equal([taken], Directory.GetDirectories(_host.Paths.ToolsDirectory));
        Assert.Equal(["TOOL.md"], Directory.GetFiles(taken).Select(Path.GetFileName));
        Assert.Equal("as it was", File.ReadAllText(Path.Combine(taken, "TOOL.md")));
        Assert.False(File.Exists(Path.Combine(_host.Paths.ToolsDirectory, "run.sh")));
    }

    [Fact]
    public async Task A_tool_is_removed_with_its_folder()
    {
        using var saved = await PutAsync("say?space=work", new(Form(), Script, Body, Create: true));

        using var removed = await _host.Client.DeleteAsync(ApiV1.Tool("say") + "?space=work", Cancellation);
        using var after = await _host.Client.GetAsync(ApiV1.Tool("say") + "?space=work", Cancellation);

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, after.StatusCode);
        Assert.False(Directory.Exists(Path.Combine(_host.Paths.ToolsDirectoryOf("work"), "say")));
    }

    [Fact]
    public async Task A_folder_Enkidu_wrote_is_shown_and_installed_as_it_was_shown()
    {
        var folder = Draft("say", secrets: "[BOT_KEY]");

        var listed = Assert.Single((await _host.Client.GetFromJsonAsync<ToolDraftList>(ApiV1.ToolDrafts, Cancellation))!.Items);
        var shown = await DetailsAsync(ApiV1.ToolDraftFiles + $"?folder={Uri.EscapeDataString(listed.Folder)}");
        using var installed = await InstallAsync(new(
            listed.Folder, shown.Fingerprint!, Secrets: new Dictionary<string, string> { ["BOT_KEY"] = "a-second-bot-token" }));

        Assert.Equal((folder, "say", (string?)null), (listed.Folder, listed.Name, listed.Problem));
        Assert.Equal(["TOOL.md", Script], shown.Files.Select(file => file.Path));
        Assert.Equal([new SecretState("BOT_KEY", false)], shown.Secrets);
        Assert.Equal(HttpStatusCode.OK, installed.StatusCode);
        var target = Path.Combine(_host.Paths.ToolsDirectory, "say");
        Assert.Equal(Body, File.ReadAllText(Path.Combine(target, Script)));
        Assert.Contains("BOT_KEY=a-second-bot-token", File.ReadAllText(_host.Paths.SecretsFile));
        // What Enkidu writes differently afterwards is the tool's update, not a second tool to install.
        Assert.Empty(await DraftsAsync());
        File.AppendAllText(Path.Combine(folder, Script), "\n# rewritten");
        File.SetLastWriteTimeUtc(Path.Combine(folder, Script), DateTime.UtcNow.AddMinutes(1));
        Assert.Empty(await DraftsAsync());
        var tool = Assert.Single((await _host.Client.GetFromJsonAsync<CustomToolList>(ApiV1.Tools, Cancellation))!.Items);
        Assert.Equal(("say", ToolTrust.New, folder), (tool.Name, tool.Trust, tool.Update));
        Assert.Equal(["say"], Directory.GetDirectories(_host.Paths.ToolsDirectory).Select(Path.GetFileName));
    }

    [Fact]
    public async Task What_changed_since_it_was_shown_is_not_installed_and_a_tool_of_the_name_is_replaced_only_when_asked()
    {
        var folder = Draft("say");
        var shown = await ShownAsync(folder);
        File.AppendAllText(Path.Combine(folder, Script), "\n# added after");

        using var stale = await InstallAsync(new(folder, shown.Fingerprint!));
        var installedAfterStale = Directory.Exists(Path.Combine(_host.Paths.ToolsDirectory, "say"));
        using var first = await InstallAsync(new(folder, (await ShownAsync(folder)).Fingerprint!));
        File.WriteAllText(Path.Combine(folder, Script), Body);
        File.SetLastWriteTimeUtc(Path.Combine(folder, Script), DateTime.UtcNow.AddMinutes(1));
        // Something only the installed tool has, such as what was added to it by hand.
        var installed = Path.Combine(_host.Paths.ToolsDirectory, "say");
        File.WriteAllText(Path.Combine(installed, "chat_id.txt"), "42");
        // With the home folder as the chat folder, what is kept of the old one must not be offered as a new draft.
        using var home = await _host.Client.PutAsJsonAsync(ApiV1.ChatFolder, new SetChatFolderRequest(_host.Paths.Home), Cancellation);
        using var again = await InstallAsync(new(folder, (await ShownAsync(folder)).Fingerprint!));
        using var replaced = await InstallAsync(new(folder, (await ShownAsync(folder)).Fingerprint!, Replace: true));

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains(ErrorCodes.DraftChanged, await stale.Content.ReadAsStringAsync(Cancellation));
        Assert.False(installedAfterStale);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Contains(ErrorCodes.AlreadyExists, await again.Content.ReadAsStringAsync(Cancellation));
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        Assert.Equal(Body, File.ReadAllText(Path.Combine(installed, Script)));
        Assert.False(File.Exists(Path.Combine(installed, "chat_id.txt")));
        var kept = Assert.Single(Directory.GetDirectories(Path.Combine(_host.Paths.Home, "removed")));
        Assert.EndsWith("-tool-say", kept);
        Assert.Equal("42", File.ReadAllText(Path.Combine(kept, "chat_id.txt")));
        Assert.Contains("# added after", File.ReadAllText(Path.Combine(kept, Script)));
        Assert.Equal(HttpStatusCode.OK, home.StatusCode);
        Assert.Empty(await DraftsAsync());
    }

    [Fact]
    public async Task Only_what_is_listed_and_can_be_read_whole_is_installed()
    {
        var binary = Draft("say");
        File.WriteAllBytes(Path.Combine(binary, "program.bin"), [0, 1, 2, 255]);
        var other = Draft("other-name", written: "say");
        var outside = Directory.CreateTempSubdirectory("enkidu-draft-").FullName;
        File.WriteAllText(Path.Combine(outside, "TOOL.md"), "---\nname: x\ndescription: x\ncommand: [a]\n---\n");

        var shown = await ShownAsync(binary);
        using var unreadable = await InstallAsync(new(binary, shown.Fingerprint!));
        using var misnamed = await InstallAsync(new(other, (await ShownAsync(other)).Fingerprint!));
        using var elsewhere = await InstallAsync(new(outside, "0"));
        using var peeked = await _host.Client.GetAsync(ApiV1.ToolDraftFiles + $"?folder={Uri.EscapeDataString(outside)}", Cancellation);
        Directory.Delete(outside, recursive: true);

        Assert.Null(Assert.Single(shown.Files, file => file.Path == "program.bin").Text);
        Assert.Equal(HttpStatusCode.BadRequest, unreadable.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, misnamed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, elsewhere.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, peeked.StatusCode);
        Assert.False(Directory.Exists(_host.Paths.ToolsDirectory));
    }

    private string Draft(string folderName, string secrets = "[]", string? written = null)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_host.Paths.FilesDirectory, "chat", folderName)).FullName;
        File.WriteAllText(
            Path.Combine(folder, "TOOL.md"),
            $"---\nname: {written ?? folderName}\ndescription: Says it.\ncommand: {JsonSerializer.Serialize(Command)}\nsecrets: {secrets}\n---\n");
        File.WriteAllText(Path.Combine(folder, Script), Body);
        return folder;
    }

    private async Task<IReadOnlyList<ToolDraftInfo>> DraftsAsync() =>
        (await _host.Client.GetFromJsonAsync<ToolDraftList>(ApiV1.ToolDrafts, Cancellation))!.Items;

    private static CustomToolForm Form(string? secret = null) => new(
        "Says a word: \"it\" # loudly", Command, JsonElement.Parse(Schema), secret is null ? [] : [secret], 30);

    private Task<HttpResponseMessage> PutAsync(string name, SaveCustomToolRequest request)
    {
        var parts = name.Split('?', 2);
        return _host.Client.PutAsJsonAsync(ApiV1.Tool(parts[0]) + (parts.Length == 2 ? $"?{parts[1]}" : ""), request, Cancellation);
    }

    private Task<HttpResponseMessage> InstallAsync(InstallToolRequest request) =>
        _host.Client.PostAsJsonAsync(ApiV1.ToolInstall, request, Cancellation);

    private Task<CustomToolDetails> ShownAsync(string folder) =>
        DetailsAsync(ApiV1.ToolDraftFiles + $"?folder={Uri.EscapeDataString(folder)}");

    private async Task<CustomToolDetails> DetailsAsync(string address) =>
        (await _host.Client.GetFromJsonAsync<CustomToolDetails>(address, Cancellation))!;
}
