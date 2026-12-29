using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Models;
using Enkidu.Core.Storage;
using Enkidu.Core.Tasks;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class WebPushApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();
    private readonly List<WebClient> _browsers = [];
    private readonly List<PushBrowser> _keys = [];
    private StubPush? _push;

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        _browsers.ForEach(browser => browser.Dispose());
        _keys.ForEach(keys => keys.Dispose());
        await _host.DisposeAsync();
        if (_push is not null)
        {
            await _push.DisposeAsync();
        }
    }

    private async Task<WebClient> PairedAsync(string domain = "localhost", string name = "phone", IChatModel? model = null)
    {
        if (_browsers.Count == 0)
        {
            Directory.CreateDirectory(_host.Paths.Home);
            File.WriteAllText(_host.Paths.ConfigFile, $"sandbox:\n  mode: off\nweb:\n  domain: {domain}\n  port: {WebClient.FreePort()}\n");
            await _host.StartAsync(model);
        }

        var browser = new WebClient(_host.Service.WebAddress!, domain);
        _browsers.Add(browser);
        using var response = await _host.Client.PostAsync(ApiV1.WebPairing, content: null, Cancellation);
        var code = (await response.Content.ReadFromJsonAsync<WebPairingCode>(Cancellation))!;
        Assert.Equal(HttpStatusCode.NoContent, await browser.PairAsync(code.Code, name));
        return browser;
    }

    private static async Task<WebPushState> StateAsync(WebClient device)
    {
        using var response = await device.SendAsync(HttpMethod.Get, ApiV1.WebPush);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<WebPushState>(Cancellation))!;
    }

    // A phone that has asked for notifications, at a push service on this computer.
    private async Task<(WebClient Phone, PushBrowser Keys)> SubscribedAsync(IChatModel model, bool details = true)
    {
        _push = await StubPush.StartAsync();
        var phone = await PairedAsync(model: model);
        var keys = new PushBrowser(_push.Endpoint("phone"));
        _keys.Add(keys);
        Assert.Equal(HttpStatusCode.NoContent, await phone.StatusAsync(HttpMethod.Put, ApiV1.WebPush, keys.Subscription(details)));
        return (phone, keys);
    }

    private static ModelOutput[] Calls(string tool, object arguments) =>
        [ListedModel.Calls("1", tool, JsonSerializer.Serialize(arguments)), new ReplyEnd("tool_calls", null)];

    private static async Task<Guid> ChatAsync(WebClient phone)
    {
        using var response = await phone.SendAsync(HttpMethod.Post, ApiV1.Conversations);
        return (await response.Content.ReadFromJsonAsync<ConversationSummary>(Cancellation))!.Id;
    }

    private static Task<HttpStatusCode> SayAsync(WebClient phone, Guid chat, string text) =>
        phone.StatusAsync(HttpMethod.Post, ApiV1.Messages(chat), new PostMessageRequest(text));

    private async Task<PendingApproval> WaitingAsync()
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var list = (await _host.Client.GetFromJsonAsync<PendingApprovalList>($"{ApiV1.Approvals}?pending", Cancellation))!;
            if (list.Items is [var waiting, ..])
            {
                return waiting;
            }

            await Task.Delay(50, Cancellation);
        }

        throw new TimeoutException("Nothing was asked.");
    }

    private async Task ReleaseAsync(string name)
    {
        var directory = _host.Paths.TasksDirectoryOf(null);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, $"{name}.md"), $"---\nname: {name}\ntitle: {name}\n---\nTidy up.");
        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask(name), content: null, Cancellation);
        released.EnsureSuccessStatusCode();
    }

    // Whether the run's report is noted as having reached the phone, waiting for either that or a problem.
    private async Task<(bool Reached, string? Problem)> ReportedAsync(string task, string? earlier = null)
    {
        using var database = new Database(_host.Paths.DatabaseFile);
        var tasks = new TaskStore(database, TimeProvider.System);
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var runs = (await _host.Client.GetFromJsonAsync<TaskRunList>(ApiV1.TaskRuns(task), Cancellation))!;
            if (runs.Items is [var run, ..] && tasks.ReportOf(run.Id) is var (reached, problem) && (reached is not null || (problem is not null && problem != earlier)))
            {
                return (reached is not null, problem);
            }

            await Task.Delay(50, Cancellation);
        }

        throw new TimeoutException("No report was noted.");
    }

    [Fact]
    public async Task An_approval_nobody_is_looking_at_arrives_is_answered_from_the_phone_and_the_reply_follows()
    {
        var (phone, keys) = await SubscribedAsync(new ListedModel(
            Calls("shell", new { command = "echo restarted" }), ListedModel.Says("Restarted it.")));
        var chat = await ChatAsync(phone);
        var state = await StateAsync(phone);

        await SayAsync(phone, chat, "restart it");
        var sent = await _push!.NextAsync();
        var asked = keys.Read(sent.Body);
        var answered = await phone.StatusAsync(
            HttpMethod.Post, ApiV1.Approval(asked.ConversationId!.Value, asked.ApprovalId!.Value), new AnswerApprovalRequest(ApprovalAnswers.Yes));
        var replied = await _push.NextAsync();
        var reply = keys.Read(replied.Body);

        Assert.StartsWith("Approve · restart it", asked.Title);
        Assert.Contains("echo restarted", asked.Body);
        Assert.Equal(chat, asked.ConversationId);
        // Anything less is held back while the phone sleeps.
        Assert.Equal(("high", "high"), (sent.Urgency, replied.Urgency));
        Assert.StartsWith("vapid t=", sent.Authorization);
        Assert.EndsWith($"k={state.PublicKey}", sent.Authorization);
        Assert.Equal(HttpStatusCode.NoContent, answered);
        Assert.Equal(("restart it", "Restarted it.", chat, null), (reply.Title, reply.Body, reply.ConversationId, reply.ApprovalId));
    }

    [Fact]
    public async Task A_chat_that_is_being_looked_at_is_not_announced_until_it_is_left()
    {
        var (phone, keys) = await SubscribedAsync(new ListedModel(
            Calls("shell", new { command = "echo restarted" }), ListedModel.Says("Done.")));
        var chat = await ChatAsync(phone);
        var looking = await phone.SendAsync(HttpMethod.Get, ApiV1.Events(chat));

        await SayAsync(phone, chat, "restart it");
        var waiting = await WaitingAsync();
        // The run asks nothing, so its report is what comes first if the question was rightly held back.
        await ReleaseAsync("nightly");
        var first = keys.Read((await _push!.NextAsync()).Body);
        looking.Dispose();
        var second = keys.Read((await _push.NextAsync()).Body);

        Assert.Equal("nightly is done", first.Title);
        Assert.Equal((waiting.ApprovalId, chat), (second.ApprovalId, second.ConversationId));
    }

    [Fact]
    public async Task A_report_reaches_the_phone_without_saying_what_when_details_are_off()
    {
        var (_, keys) = await SubscribedAsync(new ListedModel(ListedModel.Says("All tidy.")), details: false);

        await ReleaseAsync("nightly");
        var sent = await _push!.NextAsync();
        var report = keys.Read(sent.Body);

        Assert.Equal(("Enkidu", "A task finished.", null), (report.Title, report.Body, report.ApprovalId));
        Assert.Equal("high", sent.Urgency);
        Assert.Equal((true, null), await ReportedAsync("nightly"));
    }

    [Fact]
    public async Task A_question_of_a_task_is_sent_without_buttons_and_hidden_details_leave_nothing_to_press()
    {
        var (_, keys) = await SubscribedAsync(
            new ListedModel(Calls(ApprovalTools.AskUser, new { question = "Which day?" }), ListedModel.Says("Understood.")));

        await ReleaseAsync("plan");
        var asked = keys.Read((await _push!.NextAsync()).Body);

        Assert.Equal(("Question · plan", "Which day?", null), (asked.Title, asked.Body, asked.ApprovalId));
    }

    [Fact]
    public async Task No_reply_is_announced_to_a_message_written_elsewhere_or_in_a_chat_that_is_being_looked_at()
    {
        var (phone, keys) = await SubscribedAsync(new ListedModel(ListedModel.Says("Hello."), ListedModel.Says("All tidy.")));
        var elsewhere = await _host.CreateConversationAsync();
        var watched = await ChatAsync(phone);

        await _host.PostAsync(elsewhere, "hello");
        await RepliedAsync(elsewhere);
        using (await phone.SendAsync(HttpMethod.Get, ApiV1.Events(watched)))
        {
            await SayAsync(phone, watched, "hello");
            await RepliedAsync(watched);
        }

        await ReleaseAsync("nightly");

        // A reply that was announced would have come before this.
        Assert.Equal("nightly is done", keys.Read((await _push!.NextAsync()).Body).Title);
    }

    private async Task RepliedAsync(Guid chat)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var detail = (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(chat), Cancellation))!;
            if (detail.Active is null && detail.Messages.Any(message => message.Role == MessageRoles.Assistant))
            {
                return;
            }

            await Task.Delay(50, Cancellation);
        }

        throw new TimeoutException("No reply came.");
    }

    [Fact]
    public async Task A_push_service_that_fails_once_is_tried_again_and_one_that_says_gone_is_forgotten()
    {
        var (phone, keys) = await SubscribedAsync(new ListedModel(ListedModel.Says("All tidy.")));
        _push!.Answers.Enqueue(500);

        await ReleaseAsync("first");
        var (refused, taken) = (await _push.NextAsync(), await _push.NextAsync());
        var reached = await ReportedAsync("first");
        _push.Answers.Enqueue(410);
        await ReleaseAsync("second");
        await _push.NextAsync();
        var lost = await ReportedAsync("second");

        Assert.Equal((500, 201), (refused.Status, taken.Status));
        Assert.Equal("first is done", keys.Read(taken.Body).Title);
        Assert.Equal((true, null), reached);
        Assert.Equal((false, "The phone's subscription is gone."), lost);
        Assert.False((await StateAsync(phone)).On);
    }

    [Fact]
    public async Task A_report_that_did_not_arrive_is_sent_when_the_service_starts_again_and_one_that_did_is_not()
    {
        var model = new ListedModel(ListedModel.Says("All tidy."));
        var (_, keys) = await SubscribedAsync(model);

        await ReleaseAsync("arrived");
        await _push!.NextAsync();
        await ReportedAsync("arrived");
        _push.Answers.Enqueue(503);
        _push.Answers.Enqueue(503);
        await ReleaseAsync("lost");
        await _push.NextAsync();
        await _push.NextAsync();
        var before = await ReportedAsync("lost");
        await _host.StartAsync(model);
        var after = keys.Read((await _push.NextAsync()).Body);

        Assert.Equal((false, "The push service answered 503."), before);
        Assert.Equal("lost is done", after.Title);
        // The earlier failure stays noted until the new delivery is.
        Assert.Equal((true, null), await ReportedAsync("lost", before.Problem));
    }

    [Fact]
    public async Task A_device_turns_its_own_notifications_on_and_off_with_one_key_that_is_kept_as_a_secret()
    {
        var phone = await PairedAsync();
        var tablet = await PairedAsync(name: "tablet");
        using var browser = new PushBrowser("https://push.example/phone");

        var before = await StateAsync(phone);
        var put = await phone.StatusAsync(HttpMethod.Put, ApiV1.WebPush, browser.Subscription(details: false));
        var (on, other) = (await StateAsync(phone), await StateAsync(tablet));
        var signedOut = await phone.StatusAsync(HttpMethod.Post, "/auth/signout");
        await phone.SignInAsync();
        var afterSignOut = await StateAsync(phone);
        await phone.StatusAsync(HttpMethod.Put, ApiV1.WebPush, browser.Subscription());
        var deleted = await phone.StatusAsync(HttpMethod.Delete, ApiV1.WebPush);

        Assert.Equal((false, true), (before.On, before.Details));
        Assert.Equal(HttpStatusCode.NoContent, put);
        Assert.Equal((true, false, false), (on.On, on.Details, other.On));
        Assert.Equal(before.PublicKey, other.PublicKey);
        Assert.Equal(HttpStatusCode.NoContent, signedOut);
        Assert.False(afterSignOut.On);
        Assert.Equal(HttpStatusCode.NoContent, deleted);
        Assert.False((await StateAsync(phone)).On);
        var secrets = new Secrets(_host.Paths, _ => null);
        var kept = secrets.Find(Secrets.PushKeyName)!;
        Assert.StartsWith(before.PublicKey + ".", kept);
        Assert.Equal("[secret removed]", secrets.Redact(kept));
    }

    [Theory]
    [InlineData("app.example.test", "http://127.0.0.1:9/push")]
    [InlineData("localhost", "http://push.example/phone")]
    [InlineData("localhost", "ftp://push.example/phone")]
    [InlineData("localhost", "phone")]
    public async Task An_address_that_is_no_push_service_is_refused(string domain, string endpoint)
    {
        var phone = await PairedAsync(domain);
        using var browser = new PushBrowser(endpoint);

        Assert.Equal(HttpStatusCode.BadRequest, await phone.StatusAsync(HttpMethod.Put, ApiV1.WebPush, browser.Subscription()));
        Assert.False((await StateAsync(phone)).On);
    }

    [Fact]
    public async Task Keys_of_the_wrong_length_are_refused_and_the_command_line_has_no_notifications()
    {
        var phone = await PairedAsync();
        using var browser = new PushBrowser("https://push.example/phone");
        var good = browser.Subscription();

        Assert.Equal(HttpStatusCode.BadRequest, await phone.StatusAsync(HttpMethod.Put, ApiV1.WebPush, good with { P256dh = good.Auth }));
        Assert.Equal(HttpStatusCode.BadRequest, await phone.StatusAsync(HttpMethod.Put, ApiV1.WebPush, good with { Auth = "not base64!" }));
        using var fromTheCommandLine = await _host.Client.PutAsJsonAsync(ApiV1.WebPush, good, Cancellation);
        Assert.Equal(HttpStatusCode.Conflict, fromTheCommandLine.StatusCode);
    }
}
