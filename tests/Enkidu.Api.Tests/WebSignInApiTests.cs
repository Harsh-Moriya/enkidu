using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Models;
using Enkidu.Core.Tests;
using Enkidu.Service;

namespace Enkidu.Api.Tests;

public sealed partial class WebSignInApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();
    private readonly List<WebClient> _browsers = [];

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        _browsers.ForEach(browser => browser.Dispose());
        await _host.DisposeAsync();
    }

    private async Task StartAsync(string domain = "localhost", IChatModel? model = null, Func<string, string?>? environment = null)
    {
        Directory.CreateDirectory(_host.Paths.Home);
        File.WriteAllText(_host.Paths.ConfigFile, $"sandbox:\n  mode: off\nweb:\n  domain: {domain}\n  port: {TestPorts.Next()}\n");
        await _host.StartAsync(model, environment: environment);
    }

    private WebClient Browser(string domain = "localhost")
    {
        var browser = new WebClient(_host.Service.WebAddress!, domain);
        _browsers.Add(browser);
        return browser;
    }

    private async Task<WebPairingCode> CodeAsync()
    {
        using var response = await _host.Client.PostAsync(ApiV1.WebPairing, content: null, Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<WebPairingCode>(Cancellation))!;
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("app.example.test")]
    public async Task A_device_adds_its_passkey_with_a_code_and_signs_in_with_it(string domain)
    {
        await StartAsync(domain);
        var browser = Browser(domain);
        var code = await CodeAsync();

        var before = await browser.StatusAsync(HttpMethod.Get, ApiV1.Status);
        var paired = await browser.PairAsync(code.Code);
        var cookie = browser.SetCookie!;
        var withIt = await browser.StatusAsync(HttpMethod.Get, ApiV1.Status);
        var kept = browser.Cookie;
        var signedOut = await browser.StatusAsync(HttpMethod.Post, "/auth/signout");
        browser.Cookie = kept;
        var afterSignOut = await browser.StatusAsync(HttpMethod.Get, ApiV1.Status);
        browser.Cookie = null;
        var signedIn = await browser.SignInAsync();
        var again = await browser.StatusAsync(HttpMethod.Get, ApiV1.Status);

        Assert.Equal(browser.Origin, code.Url);
        Assert.Equal(
            (HttpStatusCode.Unauthorized, HttpStatusCode.NoContent, HttpStatusCode.OK, HttpStatusCode.NoContent, HttpStatusCode.Unauthorized),
            (before, paired, withIt, signedOut, afterSignOut));
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.OK), (signedIn, again));
        Assert.StartsWith("__Host-enkidu=", cookie);
        var attributes = cookie.ToLowerInvariant().Split("; ")[1..];
        Assert.Equal(["httponly", "max-age=2592000", "path=/", "samesite=strict", "secure"], attributes.Order());
    }

    [Fact]
    public async Task Without_a_session_no_route_answers_and_with_one_only_what_is_listed_does()
    {
        await StartAsync();
        var stranger = Browser();
        var device = Browser();
        await device.PairAsync((await CodeAsync()).Code);
        // Apart from signing in, and from the address another service sends the browser back to, which have their own tests.
        var routes = _host.Service.Routes
            .Where(route => !route.Route.StartsWith("/auth", StringComparison.Ordinal) && route.Route != ApiV1.SignInReturn)
            .ToList();
        var reached = new List<string>();
        var asksAgain = new List<string>();

        foreach (var (method, route) in routes)
        {
            var path = Placeholder().Replace(route, Guid.Empty.ToString());
            foreach (var (name, browser, token) in new[] { ("stranger", stranger, false), ("token", stranger, true), ("device", device, false) })
            {
                using var response = await browser.SendAsync(
                    new HttpMethod(method),
                    path,
                    change: request => request.Headers.Authorization = token ? new("Bearer", _host.Token) : null);
                if (response.StatusCode == HttpStatusCode.Forbidden
                    && (await response.Content.ReadAsStringAsync(Cancellation)).Contains(ErrorCodes.PasskeyNeeded, StringComparison.Ordinal))
                {
                    asksAgain.Add($"{name} {method} {route}");
                    continue;
                }

                // The gate says nothing about why; a route that was reached and found nothing says what it looked for.
                var refused = response.StatusCode == HttpStatusCode.Unauthorized
                    || (response.StatusCode == HttpStatusCode.NotFound
                        && !(await response.Content.ReadAsStringAsync(Cancellation)).Contains("\"detail\"", StringComparison.Ordinal));
                if (!refused)
                {
                    reached.Add($"{name} {method} {route}");
                }
            }
        }

        string[] open =
        [
            $"GET {ApiV1.Status}", $"GET {ApiV1.Conversations}", $"POST {ApiV1.Conversations}", $"GET {ApiV1.ConversationRoute}",
            $"POST {ApiV1.MessagesRoute}", $"POST {ApiV1.UploadRoute}", $"GET {ApiV1.EventsRoute}", $"POST {ApiV1.CancelTurnRoute}", $"POST {ApiV1.ApprovalRoute}",
            $"GET {ApiV1.ImageRoute}", $"GET {ApiV1.Approvals}", $"GET {ApiV1.Notices}", $"GET {ApiV1.Agents}", $"GET {ApiV1.Spaces}",
            $"GET {ApiV1.Tasks}", $"GET {ApiV1.Runs}", $"GET {ApiV1.Web}", $"DELETE {ApiV1.WebDevices}",
            $"GET {ApiV1.WebPush}", $"PUT {ApiV1.WebPush}", $"DELETE {ApiV1.WebPush}",
            $"GET {ApiV1.SentRoute}", $"GET {ApiV1.Files}", $"GET {ApiV1.FileContentRoute}",
            $"PATCH {ApiV1.ConversationRoute}", $"DELETE {ApiV1.ConversationRoute}", $"GET {ApiV1.ExportRoute}", $"POST {ApiV1.CompactRoute}", $"GET {ApiV1.Models}", $"GET {ApiV1.ImageModels}", $"GET {ApiV1.SpeechModels}", $"POST {ApiV1.Speech}", $"GET {ApiV1.Skills}",
            $"POST {ApiV1.Tasks}", $"PATCH {ApiV1.Tasks}/{{name}}", $"DELETE {ApiV1.Tasks}/{{name}}", $"POST {ApiV1.Tasks}/{{name}}/release",
            $"POST {ApiV1.Tasks}/{{name}}/hold", $"POST {ApiV1.Tasks}/{{name}}/run", $"POST {ApiV1.ReleaseAllTasks}", $"GET {ApiV1.Tasks}/{{name}}/runs",
            $"GET {ApiV1.Suggestions}", $"PATCH {ApiV1.SuggestionRoute}", $"POST {ApiV1.SuggestionApproveRoute}", $"POST {ApiV1.SuggestionRejectRoute}", $"POST {ApiV1.LearningReview}",
            $"GET {ApiV1.Changes}", $"GET {ApiV1.ChangeRoute}", $"POST {ApiV1.ChangeUndoRoute}",
            $"GET {ApiV1.Removed}", $"GET {ApiV1.RemovedPreviewRoute}", $"POST {ApiV1.RemovedRestoreRoute}", $"DELETE {ApiV1.Removed}", $"POST {ApiV1.RemovedDeleteRoute}",
            $"POST {ApiV1.Spaces}", $"GET {ApiV1.Spaces}/{{name}}", $"PATCH {ApiV1.Spaces}/{{name}}", $"DELETE {ApiV1.Spaces}/{{name}}",
            $"POST {ApiV1.Agents}", $"GET {ApiV1.Agents}/{{name}}", $"PATCH {ApiV1.Agents}/{{name}}", $"DELETE {ApiV1.Agents}/{{name}}",
            $"GET {ApiV1.Tools}", $"GET {ApiV1.Mcp}",
            $"GET {ApiV1.Knowledge}", $"GET {ApiV1.KnowledgeDocumentRoute}", $"POST {ApiV1.KnowledgeDocumentRoute}",
            $"PATCH {ApiV1.KnowledgeDocumentRoute}", $"DELETE {ApiV1.KnowledgeDocumentRoute}", $"POST {ApiV1.KnowledgeLibrarian}",
            $"GET {ApiV1.FileRoute}", $"PATCH {ApiV1.FileRoute}", $"DELETE {ApiV1.FileRoute}",
            $"GET {ApiV1.Providers}", $"GET {ApiV1.Vault}", $"GET {ApiV1.Telegram}", $"GET {ApiV1.Usage}", $"PUT {ApiV1.TimeZone}",
            $"GET {ApiV1.TelegramNotify}", $"PATCH {ApiV1.TelegramNotify}", $"POST {ApiV1.TelegramNotifyTest}",
            $"GET {ApiV1.ModelSettings}", $"PATCH {ApiV1.ModelSettings}",
            $"GET {ApiV1.Extensions}", $"GET {ApiV1.Settings}", $"PUT {ApiV1.ChatFolder}", $"GET {ApiV1.Memory}", $"GET {ApiV1.MemoryFile}", $"PUT {ApiV1.MemoryFile}", $"GET {ApiV1.Permissions}",
            $"GET {ApiV1.McpServerRoute}", $"GET {ApiV1.Accounts}", $"GET {ApiV1.GoogleAccount}", $"GET {ApiV1.MicrosoftAccount}", $"GET {ApiV1.ToolRoute}", $"GET {ApiV1.ToolDrafts}", $"DELETE {ApiV1.ToolDrafts}", $"GET {ApiV1.ToolDraftFiles}",
        ];
        string[] behindThePasskey =
        [
            $"PUT {ApiV1.ProviderKeyRoute}", $"DELETE {ApiV1.ProviderKeyRoute}", $"PUT {ApiV1.VaultEntryRoute}", $"DELETE {ApiV1.VaultEntryRoute}",
            $"PUT {ApiV1.TelegramToken}", $"POST {ApiV1.TelegramPairing}", $"DELETE {ApiV1.Telegram}", $"GET {ApiV1.Backup}",
            $"PUT {ApiV1.TelegramNotifyToken}", $"POST {ApiV1.TelegramNotifyPairing}", $"DELETE {ApiV1.TelegramNotify}",
            $"PUT {ApiV1.DailyCap}", $"PUT {ApiV1.Permissions}",
            $"PUT {ApiV1.McpServerRoute}", $"DELETE {ApiV1.McpServerRoute}", $"POST {ApiV1.McpTryRoute}",
            $"POST {ApiV1.McpSignInRoute}", $"DELETE {ApiV1.McpSignInRoute}",
            $"POST {ApiV1.GoogleSignIn}", $"PUT {ApiV1.GoogleServices}", $"DELETE {ApiV1.GoogleAccount}",
            $"POST {ApiV1.MicrosoftSignIn}", $"PUT {ApiV1.MicrosoftServices}", $"DELETE {ApiV1.MicrosoftAccount}",
            $"PUT {ApiV1.ToolRoute}", $"DELETE {ApiV1.ToolRoute}", $"POST {ApiV1.ToolInstall}",
        ];
        Assert.True(routes.Count > 40, $"only {routes.Count} routes were found");
        Assert.Equal(open.Select(route => $"device {route}").Order(), reached.Order());
        Assert.Equal(behindThePasskey.Select(route => $"device {route}").Order(), asksAgain.Order());
        Assert.Equal(HttpStatusCode.Unauthorized, await stranger.StatusAsync(HttpMethod.Post, "/auth/confirm"));
    }

    [Fact]
    public async Task Restoring_a_removed_tool_takes_the_passkey_and_restoring_a_task_does_not()
    {
        await StartAsync();
        var device = Browser();
        await device.PairAsync((await CodeAsync()).Code);
        const string Tool = "removed/20261201-100000-tool-say";
        const string Task = "removed/20261201-100000-task-brief.md";
        Directory.CreateDirectory(Path.Combine(_host.Paths.Home, "removed", "20261201-100000-tool-say"));
        File.WriteAllText(Path.Combine(_host.Paths.Home, Tool, "TOOL.md"), "---\nname: say\ndescription: Says.\ncommand: [say]\n---\n");
        File.WriteAllText(Path.Combine(_host.Paths.Home, Task), "---\nname: brief\n---\nDo.");
        var restore = (string path) => device.StatusAsync(HttpMethod.Post, ApiV1.RemovedRestoreRoute, new RestoreRemovedRequest(path));

        var tool = await restore(Tool);
        var task = await restore(Task);
        await device.ConfirmAsync();
        var confirmed = await restore(Tool);

        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.OK, HttpStatusCode.OK), (tool, task, confirmed));
    }

    [Fact]
    public async Task What_is_risky_takes_the_passkey_of_the_device_again()
    {
        await StartAsync();
        var device = Browser();
        var other = Browser();
        await device.PairAsync((await CodeAsync()).Code);
        await other.PairAsync((await CodeAsync()).Code, "laptop");
        var path = ApiV1.ProviderKey("openrouter");
        var key = new SetKeyRequest("sk-or-a-key-for-the-test");
        Task<HttpStatusCode> Set(WebClient browser) => browser.StatusAsync(HttpMethod.Put, path, key);

        var before = await Set(device);

        // Neither a touch without the fingerprint nor the passkey of another device will do.
        device.Authenticator.Verifies = false;
        var touched = await device.ConfirmAsync();
        device.Authenticator.Verifies = true;
        var challenge = await device.ChallengeAsync("/auth/confirm");
        using var borrowed = await device.FinishAsync("/auth/confirm/finish", challenge, other.Authenticator.Get(challenge.Options));
        var stillBefore = await Set(device);

        var confirmed = await device.ConfirmAsync();
        var after = await Set(device);
        var othersStill = await Set(other);

        // A new sign-in is a new session, which has confirmed nothing.
        await device.StatusAsync(HttpMethod.Post, "/auth/signout");
        await device.SignInAsync();
        var signedInAnew = await Set(device);

        Assert.Equal(
            (HttpStatusCode.Forbidden, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.Forbidden),
            (before, touched, borrowed.StatusCode, stillBefore));
        Assert.Equal(
            (HttpStatusCode.NoContent, HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden),
            (confirmed, after, othersStill, signedInAnew));
    }

    [Fact]
    public async Task The_web_app_is_told_a_pairing_code_only_just_after_the_passkey_was_used()
    {
        // A bot that has a token and reaches nothing, which is enough to make a code.
        await StartAsync(environment: name => name switch
        {
            Secrets.TelegramTokenName => "123456:a-token-for-the-test-only-0000000",
            Secrets.TelegramNotifyTokenName => "654321:a-token-for-the-test-only-0000000",
            EnkiduService.TelegramAddressVariable => "http://127.0.0.1:1/",
            _ => null,
        });
        var device = Browser();
        var other = Browser();
        await device.PairAsync((await CodeAsync()).Code);
        await other.PairAsync((await CodeAsync()).Code, "laptop");
        await device.ConfirmAsync();

        using var made = await device.SendAsync(HttpMethod.Post, ApiV1.TelegramPairing);
        var code = (await made.Content.ReadFromJsonAsync<TelegramStatus>(Cancellation))!.Pairing!.Code;
        async Task<string?> Told(WebClient browser)
        {
            using var response = await browser.SendAsync(HttpMethod.Get, ApiV1.Telegram);
            return (await response.Content.ReadFromJsonAsync<TelegramStatus>(Cancellation))!.Pairing?.Code;
        }

        var (toConfirmed, toAnother) = (await Told(device), await Told(other));
        var toTerminal = (await _host.Client.GetFromJsonAsync<TelegramStatus>(ApiV1.Telegram, Cancellation))!.Pairing?.Code;

        Assert.Equal((code, null, code), (toConfirmed, toAnother, toTerminal));

        // The bot that only sends would be moved to whoever sent it its code, so that one is kept the same way.
        using var notifyMade = await device.SendAsync(HttpMethod.Post, ApiV1.TelegramNotifyPairing);
        var notifyCode = (await notifyMade.Content.ReadFromJsonAsync<TelegramNotifyStatus>(Cancellation))!.Pairing!.Code;
        using var seen = await other.SendAsync(HttpMethod.Get, ApiV1.TelegramNotify);
        Assert.Null((await seen.Content.ReadFromJsonAsync<TelegramNotifyStatus>(Cancellation))!.Pairing);
        using var toTheOne = await device.SendAsync(HttpMethod.Get, ApiV1.TelegramNotify);
        Assert.Equal(notifyCode, (await toTheOne.Content.ReadFromJsonAsync<TelegramNotifyStatus>(Cancellation))!.Pairing?.Code);
    }

    [Fact]
    public async Task A_task_for_a_runner_is_made_or_changed_from_the_web_app_only_with_the_passkey()
    {
        const string runner = "echo";
        InstalledExtension.Running(_host.Paths, "echo", runner);
        await StartAsync();
        var folder = Directory.CreateDirectory(Path.Combine(_host.Paths.Home, "project")).FullName;
        var device = Browser();
        await device.PairAsync((await CodeAsync()).Code);
        var job = new TaskChange("build", "Build", "Build it.", Runner: runner, Folder: folder);
        var ordinary = new TaskChange("notes", "Notes", "Write them.");

        var unconfirmed = await device.StatusAsync(HttpMethod.Post, ApiV1.Tasks, job);
        var other = await device.StatusAsync(HttpMethod.Post, ApiV1.Tasks, ordinary);
        var otherChanged = await device.StatusAsync(HttpMethod.Patch, ApiV1.Task("notes"), new TaskChange(Title: "My notes"));
        var turnedIntoAJob = await device.StatusAsync(HttpMethod.Patch, ApiV1.Task("notes"), new TaskChange(Runner: runner, Folder: folder));
        await device.ConfirmAsync();
        var confirmed = await device.StatusAsync(HttpMethod.Post, ApiV1.Tasks, job);
        var another = Browser();
        await another.PairAsync((await CodeAsync()).Code, "laptop");
        var changed = await another.StatusAsync(HttpMethod.Patch, ApiV1.Task("build"), new TaskChange(Prompt: "Do something else."));

        Assert.Equal(
            (HttpStatusCode.Forbidden, HttpStatusCode.Created, HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.Created, HttpStatusCode.Forbidden),
            (unconfirmed, other, otherChanged, turnedIntoAJob, confirmed, changed));
    }

    [Fact]
    public async Task An_agents_request_for_a_task_of_a_runner_is_allowed_from_the_web_app_only_with_the_passkey()
    {
        InstalledExtension.Running(_host.Paths, "echo", "echo");
        var folder = Directory.CreateDirectory(Path.Combine(_host.Paths.Home, "project")).FullName;
        var arguments = JsonSerializer.Serialize(new { action = "create", kind = "task", name = "build", title = "Build", prompt = "Build it.", runner = "echo", folder });
        await StartAsync(model: new ListedModel([ListedModel.Calls("1", "manage", arguments), new ReplyEnd("tool_calls", null)], ListedModel.Says("Done.")));
        var device = Browser();
        await device.PairAsync((await CodeAsync()).Code);
        using var made = await device.SendAsync(HttpMethod.Post, ApiV1.Conversations);
        var chat = (await made.Content.ReadFromJsonAsync<Conversation>(Cancellation))!.Id;
        await device.StatusAsync(HttpMethod.Post, ApiV1.Messages(chat), new PostMessageRequest("make it"));
        PendingApproval? asked = null;
        for (var attempt = 0; attempt < 600 && asked is null; attempt++)
        {
            await Task.Delay(50, Cancellation);
            asked = (await _host.Client.GetFromJsonAsync<PendingApprovalList>($"{ApiV1.Approvals}?pending", Cancellation))!.Items.SingleOrDefault();
        }

        var path = ApiV1.Approval(chat, asked!.ApprovalId);
        var unconfirmed = await device.StatusAsync(HttpMethod.Post, path, new AnswerApprovalRequest(ApprovalAnswers.Yes));
        var stillAsked = (await _host.Client.GetFromJsonAsync<PendingApprovalList>($"{ApiV1.Approvals}?pending", Cancellation))!.Items.Count;
        await device.ConfirmAsync();
        var confirmed = await device.StatusAsync(HttpMethod.Post, path, new AnswerApprovalRequest(ApprovalAnswers.Yes));

        Assert.Equal((HttpStatusCode.Forbidden, 1, HttpStatusCode.NoContent), (unconfirmed, stillAsked, confirmed));
    }

    [Fact]
    public async Task A_device_chats_and_the_list_says_while_a_reply_is_being_written()
    {
        var model = new ScriptedModel();
        await StartAsync(model: model);
        var device = Browser();
        await device.PairAsync((await CodeAsync()).Code);

        using var made = await device.SendAsync(HttpMethod.Post, ApiV1.Conversations);
        var chat = (await made.Content.ReadFromJsonAsync<Conversation>(Cancellation))!.Id;
        var posted = await device.StatusAsync(HttpMethod.Post, ApiV1.Messages(chat), new PostMessageRequest("hello"));
        var during = await RunningAsync(device, chat);
        using var stream = await device.SendAsync(HttpMethod.Get, ApiV1.Events(chat));
        model.Answer("hello", "Hello to you.");
        using var reader = new StreamReader(await stream.Content.ReadAsStreamAsync(Cancellation));
        while (await reader.ReadLineAsync(Cancellation) is { } line && line != $"event: {EventTypes.TurnCompleted}")
        {
        }

        Assert.Equal(HttpStatusCode.Accepted, posted);
        Assert.True(during);
        Assert.False(await RunningAsync(device, chat));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_device_that_is_removed_or_signs_out_has_its_streams_ended_and_no_others(bool signsOut)
    {
        await StartAsync();
        var (phone, tablet) = (Browser(), Browser());
        await phone.PairAsync((await CodeAsync()).Code, "phone");
        await tablet.PairAsync((await CodeAsync()).Code, "tablet");
        using var ofPhone = await phone.SendAsync(HttpMethod.Get, ApiV1.Notices);
        using var ofTablet = await tablet.SendAsync(HttpMethod.Get, ApiV1.Notices);
        using var phoneReader = new StreamReader(await ofPhone.Content.ReadAsStreamAsync(Cancellation));
        using var tabletReader = new StreamReader(await ofTablet.Content.ReadAsStreamAsync(Cancellation));
        // Each says it is ready before anything else happens.
        await ReadPastReadyAsync(phoneReader);
        await ReadPastReadyAsync(tabletReader);

        if (signsOut)
        {
            await phone.StatusAsync(HttpMethod.Post, "/auth/signout");
        }
        else
        {
            using var removed = await _host.Client.DeleteAsync($"{ApiV1.WebDevices}?name=phone", Cancellation);
        }

        using var soon = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        soon.CancelAfter(TimeSpan.FromSeconds(10));
        var ended = await Record.ExceptionAsync(async () => Assert.Null(await phoneReader.ReadLineAsync(soon.Token)));
        Assert.True(ended is null or IOException or HttpRequestException, $"{ended}");
        var still = tabletReader.ReadLineAsync(Cancellation).AsTask();
        Assert.NotSame(still, await Task.WhenAny(still, Task.Delay(500, Cancellation)));
    }

    [Fact]
    public async Task A_device_sees_which_of_the_devices_it_is_and_can_remove_another()
    {
        await StartAsync();
        var (phone, tablet) = (Browser(), Browser());
        await phone.PairAsync((await CodeAsync()).Code, "phone");
        await tablet.PairAsync((await CodeAsync()).Code, "tablet");

        var seen = await DevicesAsync(tablet);
        var removed = await phone.StatusAsync(HttpMethod.Delete, $"{ApiV1.WebDevices}?name=tablet");

        Assert.Equal([("phone", false), ("tablet", true)], seen);
        Assert.Equal(HttpStatusCode.NoContent, removed);
        Assert.Equal(HttpStatusCode.Unauthorized, await tablet.StatusAsync(HttpMethod.Get, ApiV1.Status));
        Assert.Equal([("phone", true)], await DevicesAsync(phone));
        // The command line is no device of its own.
        var listed = await _host.Client.GetFromJsonAsync<WebState>(ApiV1.Web, Cancellation);
        Assert.DoesNotContain(listed!.Devices, device => device.Current);
    }

    private static async Task<IEnumerable<(string, bool)>> DevicesAsync(WebClient device)
    {
        using var response = await device.SendAsync(HttpMethod.Get, ApiV1.Web);
        var state = (await response.Content.ReadFromJsonAsync<WebState>(Cancellation))!;
        return [.. state.Devices.Select(listed => (listed.Name, listed.Current))];
    }

    private static async Task ReadPastReadyAsync(StreamReader reader)
    {
        while (await reader.ReadLineAsync(Cancellation) is { Length: > 0 })
        {
        }
    }

    private static async Task<bool> RunningAsync(WebClient device, Guid chat)
    {
        using var response = await device.SendAsync(HttpMethod.Get, ApiV1.Conversations);
        var listed = (await response.Content.ReadFromJsonAsync<ConversationList>(Cancellation))!;
        return listed.Items.Single(item => item.Id == chat).Running;
    }

    [Fact]
    public async Task A_made_up_cookie_and_one_of_a_removed_device_sign_nobody_in()
    {
        await StartAsync();
        var device = Browser();
        await device.PairAsync((await CodeAsync()).Code);
        var forger = Browser();
        forger.Cookie = "__Host-enkidu=" + new string('a', 43);
        var forged = await forger.StatusAsync(HttpMethod.Get, ApiV1.Status);

        new WebStore(new Core.Storage.Database(_host.Paths.DatabaseFile), TimeProvider.System).Remove("phone");
        var removed = await device.StatusAsync(HttpMethod.Get, ApiV1.Status);
        var signIn = await device.SignInAsync();

        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.BadRequest), (forged, removed, signIn));
    }

    [Fact]
    public async Task A_code_adds_one_device_and_a_failed_attempt_does_not_cost_it()
    {
        await StartAsync();
        var (first, second, third) = (Browser(), Browser(), Browser());
        var code = (await CodeAsync()).Code;

        var wrong = await first.PairAsync("AAAA-AAAA");
        first.Authenticator.Origin = "https://elsewhere.example.test";
        var elsewhere = await first.PairAsync(code);
        first.Authenticator.Origin = first.Origin;
        // Both ask while the code is good, and one answers first.
        var one = await first.ChallengeAsync("/auth/pair", new PairRequest(code, "phone"));
        var other = await second.ChallengeAsync("/auth/pair", new PairRequest(code, "tablet"));
        using var won = await first.FinishAsync("/auth/pair/finish", one, first.Authenticator.Create(one.Options));
        using var lost = await second.FinishAsync("/auth/pair/finish", other, second.Authenticator.Create(other.Options));
        var spent = await third.PairAsync(code);

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (wrong, elsewhere));
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (won.StatusCode, lost.StatusCode, spent));
        Assert.Null(second.Cookie);
        Assert.Equal(["phone"], new WebStore(new Core.Storage.Database(_host.Paths.DatabaseFile), TimeProvider.System).Devices().Select(d => d.Name));
    }

    [Fact]
    public async Task An_answer_is_taken_once_and_only_from_the_app_itself()
    {
        await StartAsync();
        var browser = Browser();
        // As a synced passkey does, so that only the answer being taken once stands against sending it again.
        browser.Authenticator.Counts = false;
        await browser.PairAsync((await CodeAsync()).Code);
        browser.Cookie = null;

        var challenge = await browser.ChallengeAsync("/auth/signin");
        var credential = browser.Authenticator.Get(challenge.Options);
        using var first = await browser.FinishAsync("/auth/signin/finish", challenge, credential);
        using var replayed = await browser.FinishAsync("/auth/signin/finish", challenge, credential);
        browser.Authenticator.Origin = "https://elsewhere.example.test";
        var phished = await browser.SignInAsync();
        browser.Authenticator.Origin = browser.Origin;
        using var stranger = Browser().Authenticator;
        var unknown = await browser.ChallengeAsync("/auth/signin");
        using var refused = await browser.FinishAsync("/auth/signin/finish", unknown, stranger.Get(unknown.Options));

        Assert.Equal(
            (HttpStatusCode.NoContent, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest),
            (first.StatusCode, replayed.StatusCode, phished, refused.StatusCode));
    }

    [Fact]
    public async Task A_touch_without_the_fingerprint_or_screen_lock_is_not_enough()
    {
        await StartAsync();
        var browser = Browser();
        var code = (await CodeAsync()).Code;

        browser.Authenticator.Verifies = false;
        var added = await browser.PairAsync(code);
        browser.Authenticator.Verifies = true;
        var verified = await browser.PairAsync(code);
        browser.Authenticator.Verifies = false;
        var signedIn = await browser.SignInAsync();

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.NoContent, HttpStatusCode.BadRequest), (added, verified, signedIn));
    }

    [Fact]
    public async Task Another_host_name_or_a_change_from_elsewhere_is_refused()
    {
        await StartAsync("app.example.test");
        var browser = Browser("app.example.test");

        var rebound = await browser.StatusAsync(HttpMethod.Get, "/", change: request => request.Headers.Host = "elsewhere.example.test");
        var local = await browser.StatusAsync(HttpMethod.Get, "/", change: request => request.Headers.Host = "localhost");
        var foreign = await browser.StatusAsync(HttpMethod.Post, "/auth/signin", change: request =>
        {
            request.Headers.Remove("Origin");
            request.Headers.Add("Origin", "https://elsewhere.example.test");
        });
        var unnamed = await browser.StatusAsync(HttpMethod.Post, "/auth/signin", change: request => request.Headers.Remove("Origin"));

        Assert.Equal(
            (HttpStatusCode.MisdirectedRequest, HttpStatusCode.MisdirectedRequest, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden),
            (rebound, local, foreign, unnamed));
    }

    [Fact]
    public async Task Attempts_from_one_address_are_limited_and_another_address_still_gets_in()
    {
        await StartAsync();
        var browser = Browser();
        var statuses = new List<HttpStatusCode>();
        // The last address is the one the proxy added; what comes before it was written by the client.
        for (var attempt = 0; attempt < 31; attempt++)
        {
            statuses.Add(await browser.StatusAsync(
                HttpMethod.Post, "/auth/signin", change: request => request.Headers.Add("X-Forwarded-For", $"10.0.0.{attempt}, 203.0.113.9")));
        }

        var other = await browser.StatusAsync(
            HttpMethod.Post, "/auth/signin", change: request => request.Headers.Add("X-Forwarded-For", "203.0.113.10"));

        Assert.Equal(Enumerable.Repeat(HttpStatusCode.OK, 30).Append(HttpStatusCode.TooManyRequests), statuses);
        Assert.Equal(HttpStatusCode.OK, other);
    }

    [Fact]
    public async Task The_app_is_served_to_anyone_with_headers_that_keep_it_to_its_own_address()
    {
        await StartAsync("app.example.test");
        var browser = Browser("app.example.test");

        using var page = await browser.SendAsync(HttpMethod.Get, "/");
        var missing = await browser.StatusAsync(HttpMethod.Get, "/assets/none.js");
        var above = await browser.StatusAsync(HttpMethod.Get, "/..%2f..%2fsecrets.env");

        Assert.Equal((HttpStatusCode.OK, "text/html"), (page.StatusCode, page.Content.Headers.ContentType?.MediaType));
        Assert.Contains("default-src 'self'", page.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("frame-ancestors 'none'", page.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", page.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("max-age=31536000", page.Headers.GetValues("Strict-Transport-Security").Single());
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (missing, above));
    }

    [Fact]
    public async Task Signing_in_is_not_on_the_listener_of_the_api()
    {
        await StartAsync();

        using var signIn = await _host.Client.PostAsync("/auth/signin", content: null, Cancellation);
        using var pair = await _host.Client.PostAsJsonAsync("/auth/pair", new PairRequest("AAAA-AAAA", "phone"), Cancellation);
        using var confirm = await _host.Client.PostAsync("/auth/confirm", content: null, Cancellation);
        using var anonymous = new HttpClient { BaseAddress = _host.Service.Address };
        using var page = await anonymous.GetAsync("/", Cancellation);

        Assert.Equal(
            (HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.Unauthorized),
            (signIn.StatusCode, pair.StatusCode, confirm.StatusCode, page.StatusCode));
    }

    [Fact]
    public async Task While_the_web_app_is_off_there_is_one_listener_and_no_code()
    {
        await _host.StartAsync();

        using var code = await _host.Client.PostAsync(ApiV1.WebPairing, content: null, Cancellation);
        using var signIn = await _host.Client.PostAsync("/auth/signin", content: null, Cancellation);

        Assert.Null(_host.Service.WebAddress);
        Assert.Equal((HttpStatusCode.Conflict, HttpStatusCode.NotFound), (code.StatusCode, signIn.StatusCode));
    }

    [GeneratedRegex(@"\{[^}]*\}")]
    private static partial Regex Placeholder();
}
