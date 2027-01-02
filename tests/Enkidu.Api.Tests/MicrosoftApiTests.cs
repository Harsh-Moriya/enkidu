using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class MicrosoftApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();
    private ListedModel _model = new(ListedModel.Says("done"));
    private Process _microsoft = null!;
    private Uri _address = null!;
    private WebClient? _browser;

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync()
    {
        (_microsoft, var url) = await StubMcp.StartHttpAsync(folder: AppContext.BaseDirectory, microsoft: true);
        _address = new Uri(new Uri(url), "/");
        Directory.CreateDirectory(_host.Paths.Home);
        File.WriteAllText(
            _host.Paths.ConfigFile, $"sandbox:\n  mode: off\ntimezone: Asia/Kolkata\nweb:\n  domain: localhost\n  port: {TestPorts.Next()}\n");
    }

    public async ValueTask DisposeAsync()
    {
        _browser?.Dispose();
        await _host.DisposeAsync();
        _microsoft.Kill();
        await _microsoft.WaitForExitAsync(CancellationToken.None);
        _microsoft.Dispose();
    }

    private async Task<WebClient> StartAsync()
    {
        await _host.StartAsync(
            _model, environment: name => name == "ENKIDU_MICROSOFT_ADDRESS" ? _address.AbsoluteUri : null);
        _browser?.Dispose();
        _browser = new WebClient(_host.Service.WebAddress!, "localhost");
        using var paired = await _host.Client.PostAsync(ApiV1.WebPairing, content: null, Cancellation);
        var code = (await paired.Content.ReadFromJsonAsync<WebPairingCode>(Cancellation))!;
        Assert.Equal(HttpStatusCode.NoContent, await _browser.PairAsync(code.Code));
        return _browser;
    }

    private async Task<MicrosoftCode> BeginAsync(WebClient browser, params string[] services)
    {
        await browser.ConfirmAsync();
        using var asked = await browser.SendAsync(
            HttpMethod.Post, ApiV1.MicrosoftSignIn, new MicrosoftSignInRequest("stub-client", services));
        asked.EnsureSuccessStatusCode();
        return (await asked.Content.ReadFromJsonAsync<MicrosoftCode>(Cancellation))!;
    }

    private async Task<MicrosoftAccountInfo> AccountAsync() =>
        (await _host.Client.GetFromJsonAsync<MicrosoftAccountInfo>(ApiV1.MicrosoftAccount, Cancellation))!;

    // The service asks Microsoft on its own time.
    private async Task<MicrosoftAccountInfo> UntilAsync(Func<MicrosoftAccountInfo, bool> reached)
    {
        MicrosoftAccountInfo account;
        while (!reached(account = await AccountAsync()))
        {
            await Task.Delay(100, Cancellation);
        }

        return account;
    }

    private async Task ConnectAsync(WebClient browser, params string[] services)
    {
        await BeginAsync(browser, services);
        await TellAsync("/approve");
        await UntilAsync(account => account.State == SignInStates.Connected);
    }

    private async Task TellAsync(string what)
    {
        using var there = new HttpClient();
        (await there.PostAsync(new Uri(_address, what), content: null, Cancellation)).EnsureSuccessStatusCode();
    }

    private async Task<string[]> AskedAsync()
    {
        using var there = new HttpClient();
        return (await there.GetFromJsonAsync<string[]>(new Uri(_address, "/log"), Cancellation))!;
    }

    [Fact]
    public async Task The_code_is_waited_for_and_the_parts_chosen_are_served_until_the_account_is_disconnected()
    {
        var browser = await StartAsync();
        var without = await browser.StatusAsync(
            HttpMethod.Post, ApiV1.MicrosoftSignIn, new MicrosoftSignInRequest("stub-client", ["mail"]));
        var code = await BeginAsync(browser, "mail");
        var waiting = await AccountAsync();
        await TellAsync("/approve");
        var connected = await UntilAsync(account => account.State == SignInStates.Connected);
        var servers = (await _host.Client.GetFromJsonAsync<McpServerList>(ApiV1.Mcp, Cancellation))!.Items;
        var ungranted = await browser.StatusAsync(HttpMethod.Put, ApiV1.MicrosoftServices, new AccountSwitches(["calendar"]));
        var off = await browser.StatusAsync(HttpMethod.Put, ApiV1.MicrosoftServices, new AccountSwitches([]));

        await _host.StopAsync();
        browser = await StartAsync();
        var stayed = await AccountAsync();
        await browser.ConfirmAsync();
        var gone = await browser.StatusAsync(HttpMethod.Delete, ApiV1.MicrosoftAccount);

        Assert.Equal(HttpStatusCode.Forbidden, without);
        Assert.Equal(("STUB-CODE", "STUB-CODE"), (code.Code, waiting.Waiting?.Code));
        Assert.Equal(SignInStates.None, waiting.State);
        Assert.Equal(("someone@outlook.com", "stub-client", null), (connected.Who, connected.ClientId, connected.Waiting));
        Assert.Equal([("mail", true, true), ("calendar", false, false), ("files", false, false)], connected.Services.Select(service => (service.Id, service.On, service.Granted)));
        Assert.Equal([("outlook", "account")], servers.Select(server => (server.Name, server.Kind)));
        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.OK), (ungranted, off));
        Assert.Equal(SignInStates.Connected, stayed.State);
        Assert.Equal(HttpStatusCode.NoContent, gone);
        Assert.Equal(SignInStates.None, (await AccountAsync()).State);
        Assert.Contains("devicecode stub-client openid email profile offline_access Mail.ReadWrite Mail.Send", await AskedAsync());
    }

    [Theory]
    [InlineData("/decline", "declined")]
    [InlineData(null, "unauthorized_client")]
    public async Task A_sign_in_that_is_not_agreed_to_says_why_and_signs_nothing_in(string? told, string why)
    {
        var browser = await StartAsync();
        string said;
        if (told is null)
        {
            await browser.ConfirmAsync();
            using var asked = await browser.SendAsync(
                HttpMethod.Post, ApiV1.MicrosoftSignIn, new MicrosoftSignInRequest("stub-unknown", ["mail"]));
            said = await asked.Content.ReadAsStringAsync(Cancellation);
        }
        else
        {
            await BeginAsync(browser, "mail");
            await TellAsync(told);
            said = (await UntilAsync(account => account.Failed is not null)).Failed!;
        }

        var after = await AccountAsync();
        Assert.Contains(why, said);
        Assert.Equal((SignInStates.None, null), (after.State, after.Waiting));
    }

    [Fact]
    public async Task Disconnecting_while_a_code_waits_gives_it_up()
    {
        var browser = await StartAsync();
        await BeginAsync(browser, "mail");

        var gone = await browser.StatusAsync(HttpMethod.Delete, ApiV1.MicrosoftAccount);
        await TellAsync("/approve");
        // Longer than the service waits between two askings.
        await Task.Delay(TimeSpan.FromSeconds(2.5), Cancellation);

        var after = await AccountAsync();
        Assert.Equal(HttpStatusCode.NoContent, gone);
        Assert.Equal((SignInStates.None, null), (after.State, after.Waiting));
    }

    [Fact]
    public async Task A_token_that_ran_out_is_renewed_with_the_newest_one_given_and_an_ended_sign_in_is_said()
    {
        _model = Calling("outlook", ("outlook__search_messages", "{}"), ("outlook__search_messages", "{}"));
        var browser = await StartAsync();
        await TellAsync("/short");
        await ConnectAsync(browser, "mail");

        var first = await SayAsync("look");
        var renewals = (await AskedAsync()).Where(line => line.StartsWith("token refresh_token", StringComparison.Ordinal)).ToList();
        await TellAsync("/revoke");
        _model.Rewind();
        var second = await SayAsync("look again");

        Assert.Contains("subject: Rent", first);
        Assert.Contains("date: 2027-01-01 10:00 +05:30", first);
        // Each renewing token is good once, so a second renewal shows that the first one's was kept.
        Assert.True(renewals.Count >= 2);
        Assert.All(renewals, line => Assert.Equal("token refresh_token", line));
        Assert.Contains("sign-in to Microsoft has ended", second);
        Assert.Equal(SignInStates.Ended, (await AccountAsync()).State);
    }

    [Theory]
    [InlineData(
        "outlook__send_message", """{"to":["friend@example.com"],"bcc":["quiet@example.com"],"subject":"Hi\nTo: someone","body":"Lunch?"}""",
        "Send message with Outlook\n\nTo: friend@example.com\nBcc: quiet@example.com\nSubject: Hi To: someone\n\nLunch?",
        "POST /me/sendMail")]
    [InlineData(
        "outlook__reply", """{"id":"m1","body":"Paid."}""",
        "Reply with Outlook\n\nTo: landlord@example.com\nSubject: Re: Rent\n\nPaid.",
        """PATCH /me/messages/d2 {"toRecipients":[{"emailAddress":{"address":"landlord@example.com"}}],"ccRecipients":[],"bccRecipients":[]}""")]
    [InlineData(
        "outlook__reply", """{"id":"m1","body":"Paid.","all":true}""",
        "Reply with Outlook\n\nTo: landlord@example.com, flatmate@example.com\nCc: agent@example.com\nSubject: Re: Rent\n\nPaid.",
        """PATCH /me/messages/d2 {"toRecipients":[{"emailAddress":{"address":"landlord@example.com"}},{"emailAddress":{"address":"flatmate@example.com"}}],"ccRecipients":[{"emailAddress":{"address":"agent@example.com"}}],"bccRecipients":[]}""")]
    [InlineData(
        "outlook__forward", """{"id":"m1","to":["friend@example.com"]}""",
        "To: friend@example.com\nForwarding: \"Rent\" from Landlord <landlord@example.com>",
        "POST /me/messages/m1/forward")]
    [InlineData(
        "outlook__trash_message", """{"id":"m1"}""",
        "Trash message with Outlook\n\nFrom: Landlord <landlord@example.com>\nSubject: Rent",
        "POST /me/messages/m1/move {\"destinationId\":\"deleteditems\"}")]
    [InlineData(
        "outlook-calendar__create_event",
        """{"subject":"Dinner","start":"2027-03-01T20:00","end":"2027-03-01T21:00","attendees":["friend@example.com"]}""",
        "Invitations go to: friend@example.com\nSubject: Dinner\nStarts: 2027-03-01T20:00",
        "POST /me/events")]
    [InlineData(
        "outlook-calendar__update_event", """{"id":"e1","location":"Downstairs"}""",
        "Sent to: agent@example.com\nEvent: Viewing\nWhere: Downstairs",
        "PATCH /me/events/e1")]
    [InlineData(
        "outlook-calendar__delete_event", """{"id":"e1"}""",
        "Cancellations go to: agent@example.com\nEvent: Viewing\nwhen: 2027-03-01 15:00 to 16:00",
        "DELETE /me/events/e1")]
    [InlineData(
        "outlook-calendar__respond_to_event", """{"id":"e1","response":"tentative"}""",
        "To: someone@outlook.com\nAnswer: maybe\nEvent: Viewing",
        "POST /me/events/e1/tentativelyAccept")]
    [InlineData(
        "onedrive__save_file", """{"path":"Documents/notes.txt","content":"Rent is 950"}""",
        "Replace file with OneDrive\n\nFile: Documents/notes.txt\n11 bytes, changed 2026-12-01 10:00 +05:30\n\nWith:\nRent is 950",
        "PUT /me/drive/items/f1/content Rent is 950")]
    [InlineData(
        "onedrive__trash_file", """{"id":"f1"}""",
        "Trash file with OneDrive\n\nFile: Documents/notes.txt",
        "DELETE /me/drive/items/f1")]
    public async Task What_reaches_someone_or_removes_something_is_asked_with_who_and_what_and_done_only_on_a_yes(
        string tool, string arguments, string shown, string done)
    {
        var server = tool[..tool.IndexOf("__", StringComparison.Ordinal)];
        _model = Calling(server, (tool, arguments));
        var browser = await StartAsync();
        await ConnectAsync(browser, "mail", "calendar", "files");

        foreach (var (answer, happens) in new[] { (ApprovalAnswers.No, false), (ApprovalAnswers.Yes, true) })
        {
            _model.Rewind();
            var chat = await _host.CreateConversationAsync();
            using var stream = await _host.FollowAsync(chat);
            await _host.PostAsync(chat, "do it");
            var asked = ApiTestHost.Data<ApprovalRequestedData>((await stream.UntilAsync(EventTypes.ApprovalRequested)).Last());
            var before = await AskedAsync();
            var said = await AnswerAsync(stream, chat, asked, answer);
            var log = (await AskedAsync()).Skip(before.Length).ToList();

            Assert.Equal(tool, asked.Tool);
            Assert.Contains(shown, asked.Summary);
            Assert.False(asked.CanGrant);
            Assert.DoesNotContain(before, line => line.StartsWith(done, StringComparison.Ordinal) && !happens);
            Assert.Equal(happens, log.Any(line => line.StartsWith(done, StringComparison.Ordinal)));
            Assert.Equal(happens, !said.Contains("declined", StringComparison.Ordinal));
            // A reply is sent once it is addressed.
            Assert.Equal(happens && tool == "outlook__reply", log.Contains("POST /me/messages/d2/send"));
        }
    }

    [Fact]
    public async Task What_stays_in_the_account_is_done_unasked_and_a_failure_is_said()
    {
        _model = Calling(
            "outlook",
            ("outlook__search_messages", """{"query":"say \"rent\""}"""),
            ("outlook__search_messages", """{"unread":true}"""),
            ("outlook__create_draft", """{"to":["friend@example.com"],"subject":"Later","body":"Not yet."}"""),
            ("outlook__mark_message", """{"id":"m1","read":true}"""),
            ("outlook__move_message", """{"id":"m1","folder":"archive"}"""),
            ("outlook__move_message", """{"id":"m1","folder":"deleteditems"}"""),
            ("outlook__get_message", """{"id":"missing"}"""),
            ("outlook__get_message", """{"id":".."}"""));
        var browser = await StartAsync();
        await ConnectAsync(browser, "mail");

        var said = await SayAsync("tidy");

        var log = await AskedAsync();
        Assert.Contains(log, line => line.StartsWith("GET /me/messages?$search=\"say \\\"rent\\\"\"", StringComparison.Ordinal));
        Assert.Contains(log, line => line.Contains("isRead eq false", StringComparison.Ordinal));
        Assert.Contains(log, line => line.StartsWith("POST /me/messages {", StringComparison.Ordinal));
        Assert.Contains(log, line => line == "PATCH /me/messages/m1 {\"isRead\":true}");
        Assert.Contains(log, line => line == "POST /me/messages/m1/move {\"destinationId\":\"archive\"}");
        // Binning is its own tool, which asks, and no other reaches the bin.
        Assert.DoesNotContain(log, line => line.Contains("deleteditems", StringComparison.Ordinal));
        Assert.Contains("inbox, archive or junkemail", said);
        Assert.Contains("The item was not found.", said);
        Assert.Contains("id is not an id.", said);
    }

    [Fact]
    public async Task Events_are_made_in_the_users_zone_and_a_change_that_reaches_no_one_asks_nothing()
    {
        _model = Calling(
            "outlook-calendar",
            ("outlook-calendar__create_event", """{"subject":"Run","start":"2027-03-01T07:00","end":"2027-03-01T08:00"}"""),
            ("outlook-calendar__create_event", """{"subject":"Away","start":"2027-03-05","end":"2027-03-07"}"""),
            ("outlook-calendar__update_event", """{"id":"own","start":"2027-03-02T07:30:00+01:00"}"""),
            // Someone else's meeting changes only in this calendar.
            ("outlook-calendar__update_event", """{"id":"theirs","location":"Mine"}"""),
            ("outlook-calendar__list_events", """{"from":"2027-03-01","to":"2027-03-02"}"""));
        var browser = await StartAsync();
        await ConnectAsync(browser, "calendar");

        var said = await SayAsync("plan");

        var log = await AskedAsync();
        Assert.Contains(log, line => line.Contains("\"start\":{\"dateTime\":\"2027-03-01T01:30:00\",\"timeZone\":\"UTC\"}", StringComparison.Ordinal));
        Assert.Contains(log, line => line.Contains("\"end\":{\"dateTime\":\"2027-03-08T00:00:00\",\"timeZone\":\"Asia/Kolkata\"}", StringComparison.Ordinal));
        Assert.Contains(log, line => line.Contains("\"isAllDay\":true", StringComparison.Ordinal));
        Assert.Contains(log, line => line.StartsWith("PATCH /me/events/own {\"start\":{\"dateTime\":\"2027-03-02T06:30:00\"", StringComparison.Ordinal));
        Assert.Contains(log, line => line.StartsWith("GET /me/calendarView?startDateTime=2027-02-28T18:30:00Z&endDateTime=2027-03-01T18:30:00Z", StringComparison.Ordinal));
        Assert.Contains(log, line => line.StartsWith("PATCH /me/events/theirs", StringComparison.Ordinal));
        Assert.Contains("invited: agent@example.com", said);
    }

    [Fact]
    public async Task Files_are_found_and_read_as_text_and_a_new_one_is_saved_unasked()
    {
        _model = Calling(
            "onedrive",
            ("onedrive__search_files", """{"query":"rent"}"""),
            ("onedrive__list_folder", """{"path":"Documents"}"""),
            ("onedrive__read_file", """{"path":"Documents/notes.txt"}"""),
            ("onedrive__read_file", """{"id":"f2"}"""),
            ("onedrive__read_file", """{"id":"f3"}"""),
            ("onedrive__read_file", """{"id":"f4"}"""),
            ("onedrive__read_file", """{"id":"f5"}"""),
            ("onedrive__save_file", """{"path":"Documents/new.txt","content":"Paid in January."}"""),
            ("onedrive__save_file", """{"path":"Documents/../../new.txt","content":"x"}"""));
        var browser = await StartAsync();
        await ConnectAsync(browser, "files");

        var said = await SayAsync("look");

        var log = await AskedAsync();
        Assert.Contains("path: Documents/notes.txt\n11 bytes, changed 2026-12-01 10:00 +05:30", said);
        Assert.Contains("folder, 3 in it", said);
        Assert.Contains("Rent is 900", said);
        Assert.Contains("The lease ends in May.", said);
        Assert.Contains("photo.jpg is not a file that can be read as text.", said);
        Assert.Contains("film.txt is larger than 20 MB", said);
        Assert.Contains("an address for the file that is not encrypted", said);
        Assert.Contains("is not a path in the drive", said);
        Assert.Contains("download f2 as pdf", log);
        // The token goes to Microsoft and not to where a file is fetched from.
        Assert.DoesNotContain(log, line => line.EndsWith("with a token", StringComparison.Ordinal));
        Assert.DoesNotContain("download f4", log);
        Assert.Single(log, line => line.StartsWith("PUT ", StringComparison.Ordinal));
        Assert.Contains("PUT /me/drive/root:/Documents/new.txt:/content?@microsoft.graph.conflictBehavior=fail Paid in January.", log);
    }

    // A model that loads the server, makes the calls one at a time and then says it is done.
    private static ListedModel Calling(string server, params (string Tool, string Arguments)[] calls) => new(
    [
        [ListedModel.Calls("0", "use_server", $$"""{"name":"{{server}}"}"""), new ReplyEnd("tool_calls", null)],
        .. calls.Select((call, number) => new ModelOutput[] { ListedModel.Calls($"{number + 1}", call.Tool, call.Arguments), new ReplyEnd("tool_calls", null) }),
        ListedModel.Says("done"),
    ]);

    // Says something in a new chat, in which nothing is to be asked, and gives what the tools answered.
    private async Task<string> SayAsync(string text)
    {
        var chat = await _host.CreateConversationAsync();
        using var stream = await _host.FollowAsync(chat);
        await _host.PostAsync(chat, text);
        var events = await stream.UntilAsync(EventTypes.TurnCompleted);
        Assert.DoesNotContain(events, entry => entry.Type == EventTypes.ApprovalRequested);
        return Told(events);
    }

    private async Task<string> AnswerAsync(ApiTestHost.EventStream stream, Guid chat, ApprovalRequestedData asked, string answer)
    {
        using var answered = await _host.Client.PostAsJsonAsync(
            ApiV1.Approval(chat, asked.ApprovalId), new AnswerApprovalRequest(answer), Cancellation);
        answered.EnsureSuccessStatusCode();
        return Told(await stream.UntilAsync(EventTypes.TurnCompleted));
    }

    private static string Told(IEnumerable<ConversationEvent> events) => string.Join(
        '\n', events.Where(entry => entry.Type == EventTypes.ToolCompleted).Select(entry => ApiTestHost.Data<ToolCompletedData>(entry).Content));
}
