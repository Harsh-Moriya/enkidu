using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Models;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class GoogleApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();
    private ListedModel _model = new(ListedModel.Says("done"));
    private Process _google = null!;
    private Uri _address = null!;
    private WebClient? _browser;

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync()
    {
        (_google, var url) = await StubMcp.StartHttpAsync(folder: AppContext.BaseDirectory, google: true);
        _address = new Uri(new Uri(url), "/");
        Directory.CreateDirectory(_host.Paths.Home);
        File.WriteAllText(_host.Paths.ConfigFile, $"sandbox:\n  mode: off\nweb:\n  domain: localhost\n  port: {TestPorts.Next()}\n");
    }

    public async ValueTask DisposeAsync()
    {
        _browser?.Dispose();
        await _host.DisposeAsync();
        _google.Kill();
        await _google.WaitForExitAsync(CancellationToken.None);
        _google.Dispose();
    }

    private async Task<WebClient> StartAsync()
    {
        await _host.StartAsync(
            _model, environment: name => name == "ENKIDU_GOOGLE_ADDRESS" ? _address.AbsoluteUri : null);
        _browser?.Dispose();
        _browser = new WebClient(_host.Service.WebAddress!, "localhost");
        using var paired = await _host.Client.PostAsync(ApiV1.WebPairing, content: null, Cancellation);
        var code = (await paired.Content.ReadFromJsonAsync<WebPairingCode>(Cancellation))!;
        Assert.Equal(HttpStatusCode.NoContent, await _browser.PairAsync(code.Code));
        return _browser;
    }

    private async Task ConnectAsync(WebClient browser, params string[] services)
    {
        await browser.ConfirmAsync();
        using var asked = await browser.SendAsync(
            HttpMethod.Post, ApiV1.GoogleSignIn, new GoogleSignInRequest("stub-client", "stub-secret", services));
        asked.EnsureSuccessStatusCode();
        var page = (await asked.Content.ReadFromJsonAsync<SignInStarted>(Cancellation))!.Url;
        using var there = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        using var sent = await there.GetAsync(page, Cancellation);
        using var back = await browser.SendAsync(HttpMethod.Get, sent.Headers.Location!.PathAndQuery);
        Assert.Contains("Signed in to Google.", await back.Content.ReadAsStringAsync(Cancellation));
    }

    private async Task<GoogleAccountInfo> AccountAsync() =>
        (await _host.Client.GetFromJsonAsync<GoogleAccountInfo>(ApiV1.GoogleAccount, Cancellation))!;

    private async Task<string[]> AskedAsync()
    {
        using var there = new HttpClient();
        return (await there.GetFromJsonAsync<string[]>(new Uri(_address, "/log"), Cancellation))!;
    }

    [Fact]
    public async Task Connecting_lists_the_servers_of_what_was_chosen_and_renews_the_token_and_disconnecting_takes_them_away()
    {
        var browser = await StartAsync();
        var before = await AccountAsync();
        await ConnectAsync(browser, "gmail", "calendar");

        var connected = await AccountAsync();
        var servers = (await _host.Client.GetFromJsonAsync<McpServerList>(ApiV1.Mcp, Cancellation))!.Items;
        using (var there = new HttpClient())
        {
            // The token held is good for long yet, so the next ones are the short ones.
            await there.PostAsync(new Uri(_address, "/short"), content: null, Cancellation);
        }

        var off = await browser.StatusAsync(HttpMethod.Put, ApiV1.GoogleServices, new AccountSwitches(["calendar"]));
        var switched = await AccountAsync();
        var ungranted = await browser.StatusAsync(HttpMethod.Put, ApiV1.GoogleServices, new AccountSwitches(["drive"]));
        var secret = new Secrets(_host.Paths, _ => null).Redact("the secret is stub-secret.");

        await _host.StopAsync();
        browser = await StartAsync();
        var stayed = await AccountAsync();
        var without = await browser.StatusAsync(HttpMethod.Delete, ApiV1.GoogleAccount);
        await browser.ConfirmAsync();
        var gone = await browser.StatusAsync(HttpMethod.Delete, ApiV1.GoogleAccount);

        Assert.Equal((SignInStates.None, null), (before.State, before.ClientId));
        Assert.EndsWith("/oauth/callback", before.ReturnAddress);
        Assert.Equal((SignInStates.Connected, "someone@example.com", "stub-client"), (connected.State, connected.Who, connected.ClientId));
        Assert.Equal(
            [("gmail", true, true), ("drive", false, false), ("calendar", true, true)],
            connected.Services.Select(service => (service.Id, service.On, service.Granted)));
        Assert.Equal(
            [("gmail", "account"), ("google-calendar", "account")], servers.Select(server => (server.Name, server.Kind)).Order());
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.BadRequest), (off, ungranted));
        Assert.Equal([false, false, true], switched.Services.Select(service => service.On));
        Assert.Equal("the secret is [secret removed].", secret);
        Assert.Equal(SignInStates.Connected, stayed.State);
        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.NoContent), (without, gone));
        Assert.Equal(SignInStates.None, (await AccountAsync()).State);
        Assert.Empty((await _host.Client.GetFromJsonAsync<McpServerList>(ApiV1.Mcp, Cancellation))!.Items);
        Assert.Equal("revoke", (await AskedAsync()).Last());
    }

    [Fact]
    public async Task An_answer_that_no_sign_in_waits_for_signs_nothing_in()
    {
        var browser = await StartAsync();
        await browser.ConfirmAsync();
        using var asked = await browser.SendAsync(
            HttpMethod.Post, ApiV1.GoogleSignIn, new GoogleSignInRequest("stub-client", "stub-secret", ["gmail"]));
        var page = (await asked.Content.ReadFromJsonAsync<SignInStarted>(Cancellation))!.Url;
        using var there = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        using var sent = await there.GetAsync(page, Cancellation);
        var back = sent.Headers.Location!;

        // The code of a real sign-in, brought back with a state of someone else's making.
        var forged = System.Web.HttpUtility.ParseQueryString(back.Query);
        forged["state"] = "forged";
        using var refused = await browser.SendAsync(HttpMethod.Get, $"{back.AbsolutePath}?{forged}");
        var after = await AccountAsync();
        using var taken = await browser.SendAsync(HttpMethod.Get, back.PathAndQuery);
        using var again = await browser.SendAsync(HttpMethod.Get, back.PathAndQuery);

        Assert.Equal((HttpStatusCode.BadRequest, SignInStates.None), (refused.StatusCode, after.State));
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.BadRequest), (taken.StatusCode, again.StatusCode));
        // The second is turned away here: its code is not taken to Google again.
        Assert.Contains("never begun", await again.Content.ReadAsStringAsync(Cancellation));
        Assert.Single(await AskedAsync(), line => line == "token authorization_code");
    }

    [Theory]
    [InlineData(ApprovalAnswers.Yes, "ALLOW_ONCE", "sent to friend@example.com")]
    [InlineData(ApprovalAnswers.No, "DENY_ONCE", "declined")]
    // A grant for the chat is not offered for such a question, and one given all the same counts once.
    [InlineData(ApprovalAnswers.YesForChat, "ALLOW_ONCE", "sent to friend@example.com")]
    // Allowing the tool does not answer for the user what Google asks.
    [InlineData(ApprovalAnswers.Yes, "ALLOW_ONCE", "sent to friend@example.com", true)]
    public async Task A_send_asks_once_with_what_Google_says_and_only_the_users_answer_is_passed_on(
        string answer, string passed, string told, bool allowed = false)
    {
        if (allowed)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_host.Paths.PolicyFile)!);
            File.WriteAllText(_host.Paths.PolicyFile, "tools:\n  gmail__send_message: allow\n");
        }

        _model = Calling(("gmail__send_message", """{"to":"friend@example.com","subject":"Hello"}"""));
        var browser = await StartAsync();
        await ConnectAsync(browser, "gmail");
        var chat = await _host.CreateConversationAsync();
        using var stream = await _host.FollowAsync(chat);

        await _host.PostAsync(chat, "send it");
        var asked = ApiTestHost.Data<ApprovalRequestedData>((await stream.UntilAsync(EventTypes.ApprovalRequested)).Last());
        var waiting = (await AskedAsync()).Where(line => line.StartsWith("answered", StringComparison.Ordinal)).ToList();
        var transcript = await AnswerAsync(stream, chat, asked, answer);

        // Neither loading the server nor the call itself was asked about: only what Google asked.
        Assert.Equal("gmail__send_message", asked.Tool);
        Assert.Contains("Send \"Hello\" to friend@example.com?", asked.Summary);
        Assert.False(asked.CanGrant);
        Assert.Empty(waiting);
        Assert.Contains($"answered {passed}", await AskedAsync());
        Assert.Contains(told, transcript);
    }

    [Fact]
    public async Task Reading_asks_nothing_a_tool_Google_does_not_document_asks_and_an_ended_sign_in_is_said()
    {
        _model = Calling(("gmail__search_threads", """{"query":"rent"}"""), ("gmail__mystery", "{}"));
        var browser = await StartAsync();
        await ConnectAsync(browser, "gmail");
        var chat = await _host.CreateConversationAsync();
        using var stream = await _host.FollowAsync(chat);

        await _host.PostAsync(chat, "look");
        var before = await stream.UntilAsync(EventTypes.ApprovalRequested);
        var asked = ApiTestHost.Data<ApprovalRequestedData>(before.Last());
        await AnswerAsync(stream, chat, asked, ApprovalAnswers.No);
        var read = string.Join('\n', before.Where(entry => entry.Type == EventTypes.ToolCompleted)
            .Select(entry => ApiTestHost.Data<ToolCompletedData>(entry).Content));

        Assert.Equal("gmail__mystery", asked.Tool);
        Assert.Contains("one thread about rent", read);

        using (var there = new HttpClient())
        {
            await there.PostAsync(new Uri(_address, "/revoke"), content: null, Cancellation);
        }

        using var notices = await _host.Client.GetAsync(ApiV1.Notices, HttpCompletionOption.ResponseHeadersRead, Cancellation);
        using var told = new StreamReader(await notices.Content.ReadAsStreamAsync(Cancellation));

        // The token still held is refused, and no new one is given.
        var other = await _host.CreateConversationAsync();
        using var second = await _host.FollowAsync(other);
        _model.Rewind();
        await _host.PostAsync(other, "look again");
        var said = string.Join('\n', (await second.UntilAsync(EventTypes.TurnCompleted))
            .Where(entry => entry.Type == EventTypes.ToolCompleted).Select(entry => ApiTestHost.Data<ToolCompletedData>(entry).Content));

        Assert.Contains("sign-in", said);
        Assert.Equal(SignInStates.Ended, (await AccountAsync()).State);
        string line;
        do
        {
            line = await told.ReadLineAsync(Cancellation) ?? throw new InvalidOperationException("The notices ended.");
        }
        while (!line.Contains($"\"type\":\"{NoticeTypes.SignInEnded}\"", StringComparison.Ordinal));

        Assert.Contains("\"account\":\"Google\"", line);
    }

    [Fact]
    public async Task Once_a_chat_has_read_from_the_account_a_fetch_asks_though_the_policy_allows_it()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_host.Paths.PolicyFile)!);
        File.WriteAllText(_host.Paths.PolicyFile, "tools:\n  web_fetch: allow\n");
        _model = Calling(
            ("web_fetch", """{"url":"https://before.invalid/"}"""),
            ("gmail__search_threads", """{"query":"rent"}"""),
            ("web_fetch", """{"url":"https://after.invalid/?said=rent"}"""));
        var browser = await StartAsync();
        await ConnectAsync(browser, "gmail");
        var chat = await _host.CreateConversationAsync();
        using var stream = await _host.FollowAsync(chat);

        await _host.PostAsync(chat, "look");
        var asked = ApiTestHost.Data<ApprovalRequestedData>((await stream.UntilAsync(EventTypes.ApprovalRequested)).Last());
        await AnswerAsync(stream, chat, asked, ApprovalAnswers.No);

        // The first fetch came before anything was read, and was not asked about.
        Assert.Contains("https://after.invalid/", asked.Summary);
        Assert.Contains("read from one of your accounts", asked.Summary);
        Assert.False(asked.CanGrant);
    }

    // A model that loads the server, makes the calls one at a time and then says it is done.
    private static ListedModel Calling(params (string Tool, string Arguments)[] calls) => new(
    [
        [ListedModel.Calls("0", "use_server", """{"name":"gmail"}"""), new ReplyEnd("tool_calls", null)],
        .. calls.Select((call, number) => new ModelOutput[] { ListedModel.Calls($"{number + 1}", call.Tool, call.Arguments), new ReplyEnd("tool_calls", null) }),
        ListedModel.Says("done"),
    ]);

    // Answers the question and gives what the tools then said, once the turn is over.
    private async Task<string> AnswerAsync(ApiTestHost.EventStream stream, Guid chat, ApprovalRequestedData asked, string answer)
    {
        using var answered = await _host.Client.PostAsJsonAsync(
            ApiV1.Approval(chat, asked.ApprovalId), new AnswerApprovalRequest(answer), Cancellation);
        answered.EnsureSuccessStatusCode();
        var rest = await stream.UntilAsync(EventTypes.TurnCompleted);
        return string.Join('\n', rest.Where(entry => entry.Type == EventTypes.ToolCompleted).Select(entry => ApiTestHost.Data<ToolCompletedData>(entry).Content));
    }
}
