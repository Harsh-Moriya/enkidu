using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Enkidu.Cli;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Models;
using Enkidu.Core.Storage;
using Enkidu.Core.Tests;
using Spectre.Console;

namespace Enkidu.Api.Tests;

public sealed class ChatSessionTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();
    private readonly ScriptedModel _model = new();
    private readonly Screen _screen = new();
    private readonly CancellationTokenSource _deadline =
        CancellationTokenSource.CreateLinkedTokenSource(ApiTestHost.Cancellation);

    public async ValueTask InitializeAsync()
    {
        _deadline.CancelAfter(TimeSpan.FromSeconds(30));
        await _host.StartAsync(_model);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        _deadline.Dispose();
    }

    [Theory]
    [InlineData("/exit")]
    [InlineData("\u001a")]
    public async Task Each_line_is_answered_in_turn_until_told_to_leave_even_after_a_failed_reply(string leave)
    {
        _model.ReplyTo("one").TryWrite("half");
        _model.ReplyTo("one").Complete(new TimeoutException("model gave up"));
        _model.Answer("two", "all of it");

        await ChatAsync(_host.Service.Address, $"one\n\n   \ntwo\n{leave}\nnever sent\n");

        Assert.Equal(
            "Type a message. /help lists the commands, and /exit leaves.\n"
            + "> half\n(The reply failed. The service log has the details.)\n"
            + "> > > all of it\n"
            + "> ",
            _screen.Text);
    }

    [Fact]
    public async Task A_message_that_is_too_long_is_said_not_to_be_sent_and_the_chat_goes_on()
    {
        _model.Answer("shorter", "Fine.");

        await ChatAsync(_host.Service.Address, $"{new string('a', PostMessageRequest.LongestContent + 1)}\nshorter\n");

        Assert.Contains("Save it as a file and name the file in your message. Your message was not sent.)", _screen.Text);
        Assert.Contains("Fine.", _screen.Text);
        Assert.Single(_model.Requests);
    }

    [Fact]
    public async Task A_file_the_model_reads_in_the_chats_folder_is_shown_as_it_happens()
    {
        var missing = "{ \"path\":\n    \"" + new string('x', 150) + "\" }";
        var model = new ListedModel(
            [ListedModel.Calls("1", "read_file", """{"path":"notes.txt"}"""), new ReplyEnd("tool_calls", null)],
            [new ReplyText("Not there yet.\n"), ListedModel.Calls("2", "read_file", missing), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("It is heron."));
        await _host.StartAsync(model);
        File.WriteAllText(Path.Combine(_host.Paths.Home, "notes.txt"), "codename: heron");

        await ChatAsync(_host.Service.Address, "which?\n");

        Assert.Contains("codename: heron", model.Requests.ElementAt(1).Messages[^1].Content);
        var lines = _screen.Text.Split('\n');
        Assert.Equal("> (read_file {\"path\":\"notes.txt\"})", lines[1]);
        Assert.Equal("Not there yet.", lines[2]);
        // However the model laid them out, long arguments and reasons are cut to a line.
        Assert.Equal($"(read_file {{ \"path\": \"{new string('x', 89)}...)", lines[3]);
        Assert.StartsWith("(read_file failed: There is no file ", lines[4]);
        Assert.EndsWith("...)", lines[4]);
        Assert.Equal(["It is heron.", "> ", ""], lines[5..]);
    }

    [Theory]
    [InlineData("y\ny\n", 2, 2, 0)]
    [InlineData("maybe\n\n A \n", 1, 2, 0)]
    [InlineData("n\nAlways\n", 2, 1, 0)]
    [InlineData("yes\nno\n", 2, 1, 0)]
    [InlineData("", 2, 0, 2)]
    public async Task A_tool_that_needs_approval_runs_as_the_answers_typed_allow(
        string answers, int questions, int reads, int unanswered)
    {
        var (model, file) = await ReadingOutsideAsync();

        await ChatAsync(_host.Service.Address, $"which?\n{answers}");

        var results = model.Requests.Last().Messages.Where(message => message.Role == MessageRoles.Tool).ToArray();
        Assert.Equal(reads, results.Count(result => result.Content.Contains("heron")));
        Assert.Equal(2 - reads, results.Count(result => result.Content.Contains("declined")));
        // What would hide the true name of a file is shown as its code.
        var named = file.Replace("\u202E", "\\u{202E}");
        Assert.Equal(
            questions,
            Regex.Count(_screen.Text, Regex.Escape($"(read_file asks for your approval: Read {named}, outside the working folder)")));
        Assert.Equal(unanswered, Regex.Count(_screen.Text, Regex.Escape("? \n(There is no more input, so the call is declined.)\n")));
        // Nothing but a recognised answer is sent.
        Assert.DoesNotContain("could not be sent", _screen.Text);
        Assert.Contains("Done.", _screen.Text);
    }

    [Fact]
    public async Task Handed_work_is_shown_with_its_chat_which_is_listed_as_handed_and_passed_over_by_resume()
    {
        var model = new ListedModel(
            [ListedModel.Calls("1", "delegate", """{"agent":"writer","task":"Note the deploy day."}"""), new ReplyEnd("tool_calls", null)],
            [ListedModel.Calls("2", "memory", """{"target":"user","action":"add","text":"Deploys on Fridays"}"""), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("Noted."),
            ListedModel.Says("Done."));
        await _host.StartAsync(model);
        var writer = Directory.CreateDirectory(Path.Combine(_host.Paths.AgentsDirectory, "writer")).FullName;
        System.IO.File.WriteAllText(Path.Combine(writer, "AGENT.md"), "---\nname: writer\ndescription: Takes notes.\n---\n");

        await ChatAsync(_host.Service.Address, "remember it\na\n");

        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));
        var chats = await service.ListConversationsAsync(ArchiveFilters.All, query: null, limit: 10, _deadline.Token);
        var linked = Assert.Single(chats, chat => chat.Kind == ConversationKinds.HandOff);
        var root = linked.ParentId!.Value;
        Assert.Contains($"(writer is working on it, in chat {ChatListing.ShortId(linked.Id)})", _screen.Text);
        Assert.Contains("(memory asks for your approval, for writer", _screen.Text);
        Assert.Contains("do not ask about memory again in this hand-off\n", _screen.Text);
        // Made the last active of the two.
        await service.PostMessageAsync(linked.Id, "and the time?", _deadline.Token);
        Assert.Equal(root, await ChatListing.LatestAsync(service, _deadline.Token));
        var first = ChatListing.Lines(await service.ListConversationsAsync(ArchiveFilters.All, query: null, limit: 10, _deadline.Token)).First();
        Assert.EndsWith($"  Note the deploy day  [handed from {ChatListing.ShortId(root)}]", first);
    }

    [Fact]
    public async Task A_sub_agents_work_is_shown_as_one_and_its_chat_is_found_only_by_naming_it()
    {
        var model = new ListedModel(
            [ListedModel.Calls("1", "spawn", """{"task":"Note the deploy day."}"""), new ReplyEnd("tool_calls", null)],
            [ListedModel.Calls("2", "shell", """{"command":"echo hi"}"""), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("Noted."),
            ListedModel.Says("Done."));
        await _host.StartAsync(model);

        await ChatAsync(_host.Service.Address, "find it\nn\n");

        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));
        var root = Assert.Single(await service.ListConversationsAsync(ArchiveFilters.All, query: null, limit: 10, _deadline.Token));
        var hidden = Assert.Single(
            await service.ListAllConversationsAsync(10, _deadline.Token), chat => chat.Kind == ConversationKinds.SubAgent);
        Assert.Equal(root.Id, hidden.ParentId);
        Assert.Contains($"(a sub-agent is working on it, in chat {ChatListing.ShortId(hidden.Id)})", _screen.Text);
        Assert.Contains("(shell asks for your approval, for a sub-agent", _screen.Text);
        Assert.Contains("do not ask about shell again in this sub-agent\n", _screen.Text);
        Assert.Equal(hidden.Id, await ChatListing.FindAsync(service, ChatListing.ShortId(hidden.Id), _deadline.Token));
    }

    [Fact]
    public async Task A_change_is_shown_line_by_line_before_the_user_answers_and_is_made_only_after_a_yes()
    {
        var file = Path.Combine(_host.Paths.Home, "plan.txt");
        var arguments = JsonSerializer.Serialize(new { path = file, old_text = "two", new_text = "2‮" });
        var model = new ListedModel(
            [ListedModel.Calls("1", "edit_file", arguments), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("Done."));
        await _host.StartAsync(model);
        System.IO.File.WriteAllText(file, "one\ntwo\n\tthree\n");

        // A change to Enkidu's folders is asked about every time, so "a" is not one of the answers.
        await ChatAsync(_host.Service.Address, "edit it\na\ny\n");

        // Each line as it is, with tabs widened and what could hide the rest written as its code.
        Assert.Contains(
            $"(edit_file asks for your approval:)\n  Edit {file}, in Enkidu's own folders, which are always asked about\n  @@ line 2 @@\n"
            + "    one\n  - two\n  + 2\\u{202E}\n        three\ny = yes, n = no (this is asked about every time)\n",
            _screen.Text);
        Assert.Equal("one\n2‮\n\tthree\n", System.IO.File.ReadAllText(file));
        Assert.Contains("Done.\n", _screen.Text);
    }

    [Theory]
    [InlineData("y\n", true)]
    [InlineData("n\n", false)]
    public async Task A_command_is_shown_whole_and_run_only_after_a_yes(string answer, bool runs)
    {
        var marker = Path.Combine(_host.Paths.Home, "marker.txt");
        var model = new ListedModel(
            [ListedModel.Calls("1", "shell", JsonSerializer.Serialize(new { command = $"echo ran > '{marker}'; echo hello" })), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("Done."));
        Directory.CreateDirectory(_host.Paths.Home);
        await _host.StartAsync(model);

        await ChatAsync(_host.Service.Address, $"run it\n{answer}");

        Assert.Contains(
            $"(shell asks for your approval:)\n  Run in {_host.Paths.Home}, and stop after 120 seconds:\n  echo ran > '{marker}'; echo hello\n",
            _screen.Text);
        var told = model.Requests.Last().Messages.Single(message => message.Role == MessageRoles.Tool).Content;
        Assert.Equal(runs, told.Contains("hello") && told.Contains("[Exit code 0]"));
        Assert.Equal(runs, System.IO.File.Exists(marker));
        Assert.Equal(!runs, told.Contains("declined"));
    }

    [Fact]
    public async Task An_answer_that_cannot_be_sent_is_asked_for_again()
    {
        var (model, _) = await ReadingOutsideAsync();
        using var link = new SeverableLink(_host.Service.Address);
        var screen = new ChatScreen(_screen);
        var asked = 0;

        await ChatAsync(link.Address, ChatInput.Lines(new StringReader("which?\n"), screen), screen, _ =>
        {
            if (Interlocked.Increment(ref asked) == 1)
            {
                link.Sever();
            }
            else
            {
                link.Restore();
            }

            return Task.FromResult<string?>("a");
        });

        Assert.Contains("(The answer could not be sent. ", _screen.Text);
        Assert.Equal(2, model.Requests.Last().Messages.Count(message => message.Content.Contains("heron")));
    }

    [Theory]
    [InlineData("answered elsewhere while asking")]
    [InlineData("answered elsewhere just before the user")]
    [InlineData("declined elsewhere")]
    [InlineData("interrupted")]
    public async Task A_question_settled_some_other_way_is_withdrawn_and_the_chat_goes_on(string how)
    {
        await ReadingOutsideAsync();
        using var interrupt = new CancellationTokenSource();
        var typed = new Queue<ChatEntry>([new ChatEntry("which?", interrupt.Token)]);
        var asked = 0;

        async Task<string?> Answer(CancellationToken withdrawn)
        {
            if (Interlocked.Increment(ref asked) > 1)
            {
                return "n";
            }

            if (how == "interrupted")
            {
                await interrupt.CancelAsync();
            }
            else
            {
                await AllowElsewhereAsync();
                if (how == "answered elsewhere just before the user")
                {
                    return "n";
                }
            }

            await Task.Delay(Timeout.Infinite, withdrawn);
            return null;
        }

        await ChatAsync(
            _host.Service.Address,
            _ => Task.FromResult(typed.TryDequeue(out var next) ? next : null),
            new ChatScreen(_screen),
            Answer);

        if (how == "interrupted")
        {
            Assert.EndsWith("\n(The reply was interrupted.)\n", _screen.Text);
            Assert.DoesNotContain("elsewhere", _screen.Text);
        }
        else
        {
            var said = how == "declined elsewhere" ? "Declined" : "Allowed";
            Assert.Contains($"\n({said} from elsewhere.)\n", _screen.Text);
            Assert.EndsWith("Done.\n", _screen.Text);
        }

        async Task AllowElsewhereAsync()
        {
            using var database = new Database(_host.Paths.DatabaseFile);
            using var connection = database.Open();
            var (asking, approval) = connection.QuerySingle<(string, string)>(
                "SELECT conversation_id, id FROM approvals WHERE status = 'pending'");
            using var response = await _host.Client.PostAsJsonAsync(
                ApiV1.Approval(Guid.Parse(asking), Guid.Parse(approval)),
                new AnswerApprovalRequest(how == "declined elsewhere" ? ApprovalAnswers.No : ApprovalAnswers.Yes),
                _deadline.Token);
            response.EnsureSuccessStatusCode();
        }
    }

    [Fact]
    public async Task Commands_are_handled_by_the_chat_and_only_messages_are_sent()
    {
        _model.Answer("/etc/hosts is missing", "noted");
        _model.Answer(" /help", "sure");

        await ChatAsync(_host.Service.Address, "/help\n/hlep me\n/etc/hosts is missing\n /help\n/exit now\nnever sent\n");

        Assert.Equal(["/etc/hosts is missing", " /help"], _model.Requests.Select(request => request.Messages[^1].Undated()));
        Assert.Contains("> /help  List the commands.\n/resume  List recent chats, or carry on with one: /resume <id>.\n/new  Start a new chat here, in the same space.\n/agent  List the agents, or start a new chat with one: /agent <name>.\n/space  List the spaces, or start a new chat in one: /space <name>, or /space none for no space.\n/model  Show or choose this chat's model and reasoning: /model, /model <words>, /model <id> [level].\n/image  Attach an image to your next message: /image <path>. /image lists them, /image clear drops them.\n/skills  List the skills. /<skill-name> [arguments] runs one.\n/tools  List the custom tools you wrote, and whether each is trusted.\n/details  Show the tool calls as the model made them, or hide them again: /details on, /details off.\n/rename  Give this chat a title: /rename <title>.\n/copy  Copy the last reply to the clipboard.\n/clear  Clear the window. The chat is kept.\n/compact  Summarize the earlier messages now, to make room.\n/exit  Leave the chat. The service keeps running.\n", _screen.Text);
        Assert.Contains("> (There is no command /hlep. /help lists the commands.)\n> noted\n> sure\n> ", _screen.Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_a_model_or_provider_sends_cannot_control_the_terminal(bool colors)
    {
        _model.ReplyTo("one").TryWrite("\u001b");
        _model.ReplyTo("one").TryWrite("[2Jred\u0007\r\u009b\tkept\nkept");
        _model.ReplyTo("one").Complete();
        _model.ReplyTo("two").Complete(new ModelException(
            TurnErrorCodes.RequestRejected, "Refused.", providerMessage: "\u001b]52;c;aGk=\u0007no"));

        await ChatAsync(_host.Service.Address, "one\ntwo\n", colors ? ColorTerminal() : null);

        // The only escapes left are the chat's own colors.
        var plain = Regex.Replace(_screen.Text, "\u001b\\[[0-9;]*m", "");
        Assert.Equal(colors, plain != _screen.Text);
        // Styled lines end as the system ends lines.
        var shown = plain.ReplaceLineEndings("\n");
        Assert.Contains("> [2Jred\tkept\nkept\n> (The reply failed. Refused. The provider said: ]52;c;aGk=no)\n", shown);
    }

    [Fact]
    public async Task Without_a_key_the_chat_says_where_to_put_one()
    {
        // The service's own providers, with no key anywhere, so nothing is sent out.
        await _host.StartAsync();

        await ChatAsync(_host.Service.Address, "question\n");

        Assert.Contains("(The reply failed. There is no OpenRouter API key. Run \"enkidu providers add openrouter\"", _screen.Text);
        Assert.Contains(_host.Paths.SecretsFile, _screen.Text);
    }

    [Fact]
    public async Task A_reply_finished_while_the_connection_was_down_is_shown_whole_and_once()
    {
        using var link = new SeverableLink(_host.Service.Address);
        _model.ReplyTo("question").TryWrite("alpha ");
        var chat = ChatAsync(link.Address, "question\n");
        await _screen.ShowsAsync("alpha ", _deadline.Token);

        link.Sever();
        _model.Answer("question", "beta");
        // Completion removes the pieces, so only the full reply can supply what was missed.
        await WaitForCompletionAsync();
        link.Restore();
        await chat;

        Assert.Contains("> alpha beta\n> \n", _screen.Text);
    }

    [Fact]
    public async Task An_interrupt_during_a_reply_cancels_it_and_the_chat_goes_on()
    {
        _model.ReplyTo("question").TryWrite("half");
        _model.Answer("another", "answered");
        using var interrupt = new CancellationTokenSource();
        var typed = new Queue<ChatEntry>([new ChatEntry("question", interrupt.Token), new ChatEntry("another")]);
        var chat = ChatAsync(
            _host.Service.Address,
            _ => Task.FromResult(typed.TryDequeue(out var next) ? next : null),
            new ChatScreen(_screen));
        await _screen.ShowsAsync("half", _deadline.Token);

        await interrupt.CancelAsync();
        await chat;

        Assert.EndsWith("half\n(The reply was interrupted.)\nanswered\n", _screen.Text);
    }

    [Fact]
    public async Task A_reply_cut_short_by_the_service_stopping_is_marked_as_interrupted()
    {
        _model.ReplyTo("question").TryWrite("half");
        var shutdown = _host.Service.WaitForShutdownAsync();
        var chat = ChatAsync(_host.Service.Address, "question\n");
        await _screen.ShowsAsync("half", _deadline.Token);

        using var stop = await _host.Client.PostAsync(ApiV1.StopService, content: null, _deadline.Token);
        await chat;
        await shutdown.WaitAsync(_deadline.Token);

        Assert.Contains("> half\n(The reply was interrupted.)\n", _screen.Text);
    }

    [Fact]
    public async Task A_message_the_service_fails_to_take_ends_the_chat_with_the_reason()
    {
        using var database = new Database(_host.Paths.DatabaseFile);
        using var connection = database.Open();
        connection.Execute("DROP TABLE messages");

        var problem = await Assert.ThrowsAnyAsync<Exception>(() => ChatAsync(_host.Service.Address, "question\n"));

        Assert.Contains("answered 500", problem.Message);
    }

    [Fact]
    public async Task A_chat_resumed_shows_what_was_said_and_goes_on_with_it()
    {
        _model.Answer("first", "one");
        _model.Answer("second", "two");
        await ChatAsync(_host.Service.Address, "first\n");
        var id = ConversationWith("first");
        _screen.Clear();

        await ChatAsync(_host.Service.Address, "second\n", resume: id);

        Assert.Equal(
            "Type a message. /help lists the commands, and /exit leaves.\nResuming: first\n> first\none\n> two\n> \n",
            _screen.Text);
        Assert.Equal(
            ["first", "one", "second"],
            _model.Requests.Last().Messages.Select(message => message.Undated()));
    }

    [Fact]
    public async Task A_chat_resumed_from_another_folder_says_where_its_tools_work()
    {
        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));
        var elsewhere = Path.Combine(Path.GetDirectoryName(_host.Paths.Home)!, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        var chat = await service.CreateConversationAsync(elsewhere, _deadline.Token);

        await ChatAsync(_host.Service.Address, "", resume: chat.Id);

        Assert.Contains($"Resuming: an empty chat\n(Its tools work in {elsewhere}, not here.)\n", _screen.Text);
    }

    [Fact]
    public async Task A_chat_with_a_service_on_another_computer_says_nothing_of_this_computers_folders()
    {
        _model.Answer("hello", "Hi.");
        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));
        var elsewhere = Path.Combine(Path.GetDirectoryName(_host.Paths.Home)!, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        var earlier = await service.CreateConversationAsync(elsewhere, _deadline.Token);

        await ChatAsync(_host.Service.Address, "hello\n", remote: true);
        await ChatAsync(_host.Service.Address, "", resume: earlier.Id, remote: true);

        // The service picks the folder, which is not the one this computer was in.
        var started = await SummaryOfAsync(ConversationWith("hello"));
        Assert.NotEqual(_host.Paths.Home, started.WorkingDirectory);
        Assert.Contains("Resuming: an empty chat\n", _screen.Text);
        Assert.DoesNotContain("not here", _screen.Text);
    }

    [Fact]
    public async Task Resume_lists_recent_chats_and_switches_to_one_by_the_end_of_its_id_and_reports_one_it_cannot_find()
    {
        _model.Answer("soup", "Pumpkin.");
        _model.Answer("bread", "Rye.");
        await ChatAsync(_host.Service.Address, "soup\n");
        await ChatAsync(_host.Service.Address, "bread\n");
        var soup = ChatListing.ShortId(ConversationWith("soup"));
        _screen.Clear();

        await ChatAsync(_host.Service.Address, $"/resume\n/resume 0000\n/resume {soup}\n/exit\n");

        var lines = _screen.Text.Split('\n');
        Assert.Matches(@"^> [0-9a-f]{8}  \d{4}-\d\d-\d\d \d\d:\d\d  bread$", lines[1]);
        Assert.Matches(@"^[0-9a-f]{8}  \d{4}-\d\d-\d\d \d\d:\d\d  soup$", lines[2]);
        Assert.Equal("/resume <id> carries on with one of them.", lines[3]);
        Assert.StartsWith("> (No chat has an id ending in 0000.", lines[4]);
        Assert.Contains("Resuming: soup\n> soup\nPumpkin.\n", _screen.Text);
    }

    [Fact]
    public async Task Resume_with_no_earlier_chat_says_so()
    {
        await ChatAsync(_host.Service.Address, "/resume\n");

        Assert.Contains("(There are no earlier chats.)", _screen.Text);
    }

    [Fact]
    public async Task A_chat_resumed_while_a_reply_is_being_written_shows_it_and_puts_its_question_to_the_user()
    {
        var (model, _) = await ReadingOutsideAsync();
        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));
        var chat = await service.CreateConversationAsync(_host.Paths.Home, _deadline.Token);
        await service.PostMessageAsync(chat.Id, "which?", _deadline.Token);
        using var database = new Database(_host.Paths.DatabaseFile);
        using var connection = database.Open();
        while (connection.ExecuteScalar<long>("SELECT COUNT(*) FROM approvals WHERE status = 'pending'") == 0)
        {
            await Task.Delay(20, _deadline.Token);
        }

        await ChatAsync(_host.Service.Address, "y\ny\n", resume: chat.Id);

        Assert.Contains("Resuming: which?\n> which?\n", _screen.Text);
        Assert.Contains("asks for your approval", _screen.Text);
        Assert.Contains("Done.", _screen.Text);
        Assert.Equal(2, model.Requests.Last().Messages.Count(message => message.Content.Contains("heron")));
    }

    [Fact]
    public async Task A_question_in_a_chat_numbers_its_options_and_a_number_is_the_answer()
    {
        var model = new ListedModel(
            [ListedModel.Calls("1", ApprovalTools.AskUser, """{"question":"How do you want to go?","options":[{"label":"Train","detail":"12 hours"},{"label":"Flight"}]}"""), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("Booked."));
        await _host.StartAsync(model);

        await ChatAsync(_host.Service.Address, "plan the trip\n2\n/quit\n");

        Assert.Contains("  How do you want to go?\n  1. Train: 12 hours\n  2. Flight\n", _screen.Text);
        Assert.Contains("type a number, or an answer of your own", _screen.Text);
        Assert.Contains("The user answered: Flight", model.Requests.Last().Messages.Single(message => message.Role == MessageRoles.Tool).Content);
    }

    [Theory]
    [InlineData("\n  \nFriday, after lunch  \n", "The user answered: Friday, after lunch")]
    [InlineData("/skip\n", "The user chose not to answer.")]
    [InlineData("", "The user chose not to answer.")]
    public async Task A_chat_resumed_in_a_task_run_that_asks_reads_the_question_and_sends_what_is_typed(string typed, string told)
    {
        var model = new ListedModel(
            [ListedModel.Calls("1", ApprovalTools.AskUser, """{"question":"Which day do we deploy?"}"""), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("Understood."));
        await _host.StartAsync(model);
        Directory.CreateDirectory(_host.Paths.TasksDirectoryOf(null));
        System.IO.File.WriteAllText(Path.Combine(_host.Paths.TasksDirectoryOf(null), "plan.md"), "---\nname: plan\ntitle: Plan\n---\nPlan the deploy.");
        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("plan"), content: null, _deadline.Token);
        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));
        PendingApproval waiting;
        while ((waiting = (await service.ListPendingApprovalsAsync(_deadline.Token)).Items.FirstOrDefault()!) is null)
        {
            await Task.Delay(20, _deadline.Token);
        }

        await ChatAsync(_host.Service.Address, typed, resume: waiting.ConversationId);

        Assert.Equal(1, Regex.Count(_screen.Text, Regex.Escape("(The agent asks you: Which day do we deploy?)")));
        Assert.Contains("type your answer, or /skip to leave it unanswered", _screen.Text);
        Assert.Contains(told, model.Requests.Last().Messages.Single(message => message.Role == MessageRoles.Tool).Content);
        Assert.Contains("Understood.", _screen.Text);
        Assert.Equal(typed.Length == 0, _screen.Text.Contains("(There is no more input, so the question is left unanswered.)"));
        Assert.DoesNotContain("could not be sent", _screen.Text);
    }

    [Fact]
    public async Task An_answer_too_long_to_send_is_not_sent_and_the_next_line_is()
    {
        var model = new ListedModel(
            [ListedModel.Calls("1", ApprovalTools.AskUser, """{"question":"Which day do we deploy?"}"""), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("Understood."));
        await _host.StartAsync(model);
        Directory.CreateDirectory(_host.Paths.TasksDirectoryOf(null));
        System.IO.File.WriteAllText(Path.Combine(_host.Paths.TasksDirectoryOf(null), "plan.md"), "---\nname: plan\ntitle: Plan\n---\nPlan the deploy.");
        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("plan"), content: null, _deadline.Token);
        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));
        PendingApproval waiting;
        while ((waiting = (await service.ListPendingApprovalsAsync(_deadline.Token)).Items.FirstOrDefault()!) is null)
        {
            await Task.Delay(20, _deadline.Token);
        }

        await ChatAsync(_host.Service.Address, $"{new string('x', ApprovalAnswers.LongestReply + 1)}\nok\n", resume: waiting.ConversationId);

        Assert.Contains("The user answered: ok", model.Requests.Last().Messages.Single(message => message.Role == MessageRoles.Tool).Content);
        Assert.DoesNotContain("could not be sent", _screen.Text);
    }

    [Theory]
    [InlineData(false, "(Answered from elsewhere.)")]
    [InlineData(true, "(Left unanswered from elsewhere.)")]
    public async Task A_question_that_is_answered_somewhere_else_is_withdrawn_and_says_how(bool declined, string said)
    {
        var model = new ListedModel(
            [ListedModel.Calls("1", ApprovalTools.AskUser, """{"question":"Which day do we deploy?"}"""), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("Understood."));
        await _host.StartAsync(model);
        Directory.CreateDirectory(_host.Paths.TasksDirectoryOf(null));
        System.IO.File.WriteAllText(Path.Combine(_host.Paths.TasksDirectoryOf(null), "plan.md"), "---\nname: plan\ntitle: Plan\n---\nPlan the deploy.");
        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("plan"), content: null, _deadline.Token);
        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));
        PendingApproval waiting;
        while ((waiting = (await service.ListPendingApprovalsAsync(_deadline.Token)).Items.FirstOrDefault()!) is null)
        {
            await Task.Delay(20, _deadline.Token);
        }

        async Task<string?> Answer(CancellationToken withdrawn)
        {
            await service.AnswerApprovalAsync(
                waiting.ConversationId, waiting.ApprovalId, declined ? ApprovalAnswers.No : ApprovalAnswers.Reply, _deadline.Token, declined ? null : "Friday");
            await Task.Delay(Timeout.Infinite, withdrawn);
            return null;
        }

        await ChatAsync(_host.Service.Address, _ => Task.FromResult<ChatEntry?>(null), new ChatScreen(_screen), Answer, waiting.ConversationId);

        Assert.Contains($"\n{said}\n", _screen.Text);
        Assert.Contains("Understood.", _screen.Text);
    }

    [Fact]
    public async Task A_model_and_level_typed_after_model_are_used_from_the_next_message()
    {
        _model.Answer("hi", "hello");

        await ChatAsync(_host.Service.Address, "/model test/plain low\nhi\n/exit\n");

        Assert.Contains("> (Model: openrouter:test/plain, reasoning: low. From the next message.)\n> hello\n", _screen.Text);
        var asked = Assert.Single(_model.Requests);
        Assert.Equal((CatalogModels.Plain, "low"), (asked.Model, asked.Reasoning));
    }

    [Fact]
    public async Task A_level_alone_changes_only_the_level_and_default_goes_back_to_the_models_own()
    {
        await ChatAsync(_host.Service.Address, "/model high\n/model default\n/model low\n/exit\n");

        Assert.Contains("> (Model: the default, reasoning: high. From the next message.)\n", _screen.Text);
        Assert.Contains("> (Model: the default, reasoning: the model's own default. From the next message.)\n", _screen.Text);
        Assert.Contains("> (Model: the default, reasoning: low. From the next message.)\n", _screen.Text);
    }

    [Fact]
    public async Task Model_alone_says_what_the_chat_uses_and_how_to_change_it()
    {
        await ChatAsync(_host.Service.Address, "/model\n/model openrouter:test/thinker\n/model\n/exit\n");

        Assert.Contains($"> Model: {EnkiduConfig.BuiltInDefaultModel} (the default)\nReasoning: the model's own default\n", _screen.Text);
        Assert.Contains("Levels: off, low, medium, high, xhigh, max, or default for the model's own.", _screen.Text);
        Assert.Contains("> Model: openrouter:test/thinker\nReasoning: the model's own default\n", _screen.Text);
    }

    [Fact]
    public async Task Words_that_fit_several_models_list_them_and_change_nothing()
    {
        await ChatAsync(_host.Service.Address, "/model test\n/model zucchini\n/model\n/exit\n");

        var lines = _screen.Text.Split('\n');
        Assert.Equal(
            ["openrouter:test/plain  100K  $1/$2  reasoning: off,low,high", "openrouter:test/silent  100K  $1/$2  reasoning: model's own", "openrouter:test/thinker  100K  $1/$2  reasoning: low,high (always on)"],
            lines[1..4].Select(line => line.TrimStart('>', ' ')));
        Assert.Contains("/model <id> chooses one, with a level after it if you want one.", _screen.Text);
        Assert.Contains("(No model matches \"zucchini\". \"enkidu models\" lists them.)", _screen.Text);
        Assert.Contains("(the default)", _screen.Text);
    }

    [Theory]
    [InlineData("/model openrouter:test/thinker off", "accepts these reasoning levels: low, high.)")]
    [InlineData("/model test/silent low", "does not say which reasoning levels it accepts, so only its own default can be used.)")]
    [InlineData("/model test/no-tools", "(No model matches \"test/no-tools\".")]
    public async Task A_choice_the_service_refuses_is_reported_and_the_chat_goes_on(string typed, string said)
    {
        _model.Answer("hi", "hello");

        await ChatAsync(_host.Service.Address, $"{typed}\nhi\n/exit\n");

        Assert.Contains(said, _screen.Text);
        Assert.Contains("> hello\n", _screen.Text);
        Assert.Equal(("openrouter:deepseek/deepseek-v4.1-flash", null), (_model.Requests.Single().Model, _model.Requests.Single().Reasoning));
    }

    [Fact]
    public async Task At_a_terminal_the_model_and_then_its_level_are_picked_from_lists()
    {
        var shown = new List<(string Title, string[] Labels)>();
        var picks = new Queue<int>([4, 2]);
        ChooseEntry choose = (title, labels, _) =>
        {
            shown.Add((title, [.. labels]));
            return Task.FromResult(picks.Dequeue());
        };
        _model.Answer("hi", "hello");

        await ChatAsync(_host.Service.Address, "/model\nhi\n/exit\n", choose: choose);

        Assert.Equal(2, shown.Count);
        Assert.Equal($"(keep {EnkiduConfig.BuiltInDefaultModel})", shown[0].Labels[0]);
        Assert.Equal(
            [EnkiduConfig.BuiltInDefaultModel, CatalogModels.Plain, CatalogModels.Silent, CatalogModels.Thinker],
            shown[0].Labels[1..].Select(label => label.Split(' ')[0]));
        Assert.Contains("[default]", shown[0].Labels[1]);
        Assert.Equal("Reasoning for openrouter:test/thinker", shown[1].Title);
        Assert.Equal(["(the model's own default)", "low", "high"], shown[1].Labels);
        var asked = Assert.Single(_model.Requests);
        Assert.Equal((CatalogModels.Thinker, "high"), (asked.Model, asked.Reasoning));
    }

    [Fact]
    public async Task Keeping_the_model_in_the_picker_still_offers_its_levels_and_a_model_with_none_gets_no_second_list()
    {
        var calls = 0;
        var picks = new Queue<int>([0, 3, 1]);
        ChooseEntry choose = (_, _, _) =>
        {
            calls++;
            return Task.FromResult(picks.Dequeue());
        };

        await ChatAsync(_host.Service.Address, "/model\n/model silent\n/exit\n", choose: choose);

        // The default model's levels are off, low and high, and the third entry is high. Silent has none to pick.
        Assert.Equal(3, calls);
        Assert.Contains("(Model: the default, reasoning: high. From the next message.)", _screen.Text);
        Assert.Contains("(Model: openrouter:test/silent, reasoning: the model's own default. From the next message.)", _screen.Text);
    }

    [Fact]
    public async Task A_model_asked_for_on_the_command_line_is_given_to_the_chat_before_it_starts()
    {
        _model.Answer("hi", "hello");

        await ChatAsync(_host.Service.Address, "hi\n/exit\n", choice: new ChatChoice(CatalogModels.Plain, "low"));

        Assert.StartsWith(
            "Type a message. /help lists the commands, and /exit leaves.\n(Model: openrouter:test/plain, reasoning: low. From the next message.)\n> hello\n",
            _screen.Text);
        Assert.Equal((CatalogModels.Plain, "low"), (_model.Requests.Single().Model, _model.Requests.Single().Reasoning));
    }

    [Fact]
    public async Task Skills_are_listed_with_the_folders_that_were_left_out_and_say_how_to_add_one_when_there_are_none()
    {
        await ChatAsync(_host.Service.Address, "/skills\n/exit\n");
        var none = _screen.Text;
        AddSkill("tidy","---\nname: tidy\ndescription: Tidy up the folder.\n---\nSort the files.");
        AddSkill("broken", "no front matter");
        _screen.Clear();

        await ChatAsync(_host.Service.Address, "/skills\n/exit\n");

        Assert.Contains("> (There are no skills. A skill is a folder holding a SKILL.md", none);
        Assert.Contains(
            "> tidy  Tidy up the folder.\n(Left out: broken. SKILL.md must start with a --- block holding name and description.)\n/<skill-name> [arguments] runs one.\n",
            _screen.Text);
    }

    [Fact]
    public async Task Custom_tools_are_listed_with_whether_each_is_trusted_and_say_how_to_add_one_when_there_are_none()
    {
        await ChatAsync(_host.Service.Address, "/tools\n/exit\n");
        var none = _screen.Text;
        var folder = Directory.CreateDirectory(Path.Combine(_host.Paths.ToolsDirectory, "lookup")).FullName;
        File.WriteAllText(Path.Combine(folder, "TOOL.md"), "---\nname: lookup\ndescription: Finds an invoice.\ncommand: [python, lookup.py]\n---\n");
        _screen.Clear();

        await ChatAsync(_host.Service.Address, "/tools\n/exit\n");

        Assert.Contains("> (There are no custom tools. A tool is a folder holding a TOOL.md", none);
        Assert.Contains("> lookup  Finds an invoice. (new, asks before it runs)\n", _screen.Text);
    }

    [Fact]
    public async Task A_skill_typed_as_a_command_is_asked_for_in_a_message_and_loaded_by_the_model_without_a_question()
    {
        AddSkill("tidy", "---\nname: tidy\ndescription: Tidy up the folder.\n---\nSort the files by kind.");
        var model = new ListedModel(
            [ListedModel.Calls("1", "load_skill", """{"name":"tidy"}"""), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("Sorted."));
        await _host.StartAsync(model);

        await ChatAsync(_host.Service.Address, "/tidy the downloads folder\n/tidy\n/exit\n");

        var asked = model.Requests.ToArray();
        Assert.Equal(
            "Use the skill tidy now: call load_skill with that name first, then follow it. What it is for this time: the downloads folder",
            asked[0].Messages[^1].Undated());
        Assert.Contains("# Skills\n\nA skill holds", asked[0].SystemPrompt);
        Assert.Contains("- tidy: Tidy up the folder.", asked[0].SystemPrompt);
        Assert.Contains("Sort the files by kind.", asked[1].Messages[^1].Content);
        Assert.Contains("> (load_skill {\"name\":\"tidy\"})\nSorted.\n", _screen.Text);
    }

    [Fact]
    public async Task A_command_of_the_chat_comes_before_a_skill_of_the_same_name_and_an_unknown_one_is_still_not_sent()
    {
        AddSkill("help", "---\nname: help\ndescription: Not reachable by name.\n---\nBody");
        _model.Answer("hi", "hello");

        await ChatAsync(_host.Service.Address, "/help\n/nothing\nhi\n/exit\n");

        Assert.Equal(["hi"], _model.Requests.Select(request => request.Messages[^1].Undated()));
        Assert.Contains("> /help  List the commands.\n", _screen.Text);
        Assert.Contains("(There is no command /nothing. /help lists the commands.)", _screen.Text);
    }

    [Fact]
    public async Task Compact_summarizes_what_was_said_and_says_when_there_is_nothing_more_to_summarize()
    {
        var model = new ListedModel(ListedModel.Says("hello"), ListedModel.Says("They greeted each other."));
        await _host.StartAsync(model);

        await ChatAsync(_host.Service.Address, "/compact\nhi\n/compact\n/compact\n/exit\n");

        Assert.Contains("> (There is nothing to summarize yet.)\n> hello\n> (Summarized 1 earlier turn: about 2 tokens down to 7.)\n> (There is nothing to summarize yet.)\n", _screen.Text);
    }

    [Fact]
    public async Task A_summary_made_to_make_room_is_reported_before_the_reply()
    {
        var long1 = new string('a', 20_000);
        var model = new ListedModel(ListedModel.Says(long1), ListedModel.Says("SUMMARY"), ListedModel.Says("done"));
        await _host.StartAsync(
            model,
            catalog: CatalogModels.Of(CatalogModels.Entry(EnkiduConfig.BuiltInDefaultModel, context: 20_000), CatalogModels.Entry(EnkiduConfig.BuiltInCheapModel)));

        await ChatAsync(_host.Service.Address, $"{long1}\n{long1}\n/exit\n");

        Assert.Contains("(Summarized 1 earlier turn to make room: about 11429 tokens down to 2.)\ndone\n", _screen.Text);
        Assert.Equal(EnkiduConfig.BuiltInCheapModel, model.Requests.ElementAt(1).Model);
    }

    [Fact]
    public async Task A_new_chat_with_an_agent_says_so_and_the_conversation_records_the_agent()
    {
        var writer = AddAgent("writer");
        _model.Answer("hello", "Hi.");

        await ChatAsync(_host.Service.Address, "hello\n", agent: writer);

        Assert.Contains("(Chatting with the agent writer.)\n> Hi.\n", _screen.Text);
        Assert.Equal(writer.Id, await AgentOfAsync(ConversationWith("hello")));
    }

    [Fact]
    public async Task A_chat_with_the_lead_agent_says_nothing_of_it_and_records_none()
    {
        var lead = (await ListAgentsAsync()).Items[0];
        _model.Answer("hello", "Hi.");

        await ChatAsync(_host.Service.Address, "hello\n", agent: lead);

        Assert.DoesNotContain("Chatting with", _screen.Text);
        Assert.Null(await AgentOfAsync(ConversationWith("hello")));
    }

    [Fact]
    public async Task Agent_lists_the_agents_and_with_a_name_starts_a_new_chat_that_keeps_that_agent()
    {
        var writer = AddAgent("writer");
        _model.Answer("before", "One.");
        _model.Answer("after", "Two.");

        await ChatAsync(_host.Service.Address, "before\n/agent\n/agent writer\nafter\n");

        Assert.Contains("enkidu (lead)  The lead agent, used when a chat names no other agent.\nwriter  Test agent.\n", _screen.Text);
        Assert.Contains("/agent <name> starts a new chat with that agent.", _screen.Text);
        Assert.Contains("(A new chat with the agent writer.)", _screen.Text);
        var (before, after) = (ConversationWith("before"), ConversationWith("after"));
        Assert.NotEqual(before, after);
        Assert.Null(await AgentOfAsync(before));
        Assert.Equal(writer.Id, await AgentOfAsync(after));
        // The new chat starts clean: the model is not given what was said in the old one.
        Assert.Equal(["after"], _model.Requests.Last().Messages.Select(message => message.Undated()));
    }

    [Fact]
    public async Task An_agent_that_does_not_exist_is_reported_with_the_names_there_are_and_the_chat_goes_on()
    {
        AddAgent("writer");
        _model.Answer("still here", "Yes.");

        await ChatAsync(_host.Service.Address, "/agent nobody\nstill here\n");

        Assert.Contains("(There is no agent named nobody. The agents are: enkidu, writer.)", _screen.Text);
        Assert.Contains("> Yes.", _screen.Text);
    }

    [Fact]
    public async Task A_resumed_chat_names_its_agent_or_says_the_lead_agent_answers_when_it_is_gone()
    {
        var writer = AddAgent("writer");
        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));
        var chat = await service.CreateConversationAsync(_host.Paths.Home, _deadline.Token, writer.Id);
        _model.Answer("hello", "Hi.");
        await service.PostMessageAsync(chat.Id, "hello", _deadline.Token);

        await ChatAsync(_host.Service.Address, "", resume: chat.Id);
        var named = _screen.Text;
        Directory.Delete(Path.Combine(_host.Paths.AgentsDirectory, "writer"), recursive: true);
        _screen.Clear();
        await ChatAsync(_host.Service.Address, "", resume: chat.Id);

        Assert.Contains("(Agent: writer.)", named);
        Assert.Contains("(Its agent can no longer be read, so the lead agent answers and no tool runs without your yes.)", _screen.Text);
    }

    private AgentInfo AddAgent(string name)
    {
        var directory = Path.Combine(_host.Paths.AgentsDirectory, name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "AGENT.md"), $"---\nname: {name}\ndescription: Test agent.\n---\nWork.");
        return ListAgentsAsync().GetAwaiter().GetResult().Items.Single(agent => agent.Name == name);
    }

    private async Task<AgentList> ListAgentsAsync()
    {
        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));
        return await service.ListAgentsAsync(_deadline.Token);
    }

    private async Task<Guid?> AgentOfAsync(Guid conversationId)
    {
        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));
        return (await service.GetConversationAsync(conversationId, _deadline.Token)).Summary.AgentId;
    }

    private void AddSkill(string folder, string content)
    {
        var directory = Path.Combine(_host.Paths.SkillsDirectory, folder);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "SKILL.md"), content);
    }

    private IAnsiConsole ColorTerminal()
    {
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.Yes,
            ColorSystem = ColorSystemSupport.Standard,
            Out = new AnsiConsoleOutput(_screen),
        });
        // Wide enough that no line is wrapped.
        console.Profile.Width = 200;
        return console;
    }

    private async Task ChatAsync(
        Uri address,
        string typed,
        IAnsiConsole? colors = null,
        Guid? resume = null,
        ChatChoice? choice = null,
        ChooseEntry? choose = null,
        AgentInfo? agent = null,
        SpaceInfo? space = null,
        bool remote = false)
    {
        var screen = new ChatScreen(_screen, colors);
        var input = new StringReader(typed);
        await ChatAsync(address, ChatInput.Lines(input, screen), screen, ChatInput.Answers(input, screen), resume, choice, choose, agent, space, remote);
    }

    private async Task ChatAsync(
        Uri address,
        ReadEntry read,
        ChatScreen screen,
        ReadAnswer? answer = null,
        Guid? resume = null,
        ChatChoice? choice = null,
        ChooseEntry? choose = null,
        AgentInfo? agent = null,
        SpaceInfo? space = null,
        bool remote = false)
    {
        using var service = new ServiceClient(new ServiceEndpoint(address, _host.Token));
        Directory.CreateDirectory(_host.Paths.Home);
        await new ChatSession(service, _host.Paths.Home, read, answer ?? NoQuestions, screen, resume, choice, choose, agent, space, remote).RunAsync(_deadline.Token);
    }

    [Fact]
    public async Task Space_lists_the_spaces_and_with_a_name_starts_a_new_chat_there_with_its_lead_skills_and_folder()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_host.Paths.Home, "billing")).FullName;
        AddSpace("work", $"lead: reviewer\nworking_folder: {folder}\n");
        AddSpaceFile("work", "agents/reviewer/AGENT.md", "---\nname: reviewer\ndescription: Reviews.\n---\nBe strict.");
        AddSpaceFile("work", "skills/oncall/SKILL.md", "---\nname: oncall\ndescription: Reads the notes.\n---\nRead them.");
        _model.Answer("before", "One.");
        _model.Answer("inside", "Two.");
        _model.Answer("after", "Three.");

        await ChatAsync(_host.Service.Address, "before\n/space\n/space work\ninside\n/skills\n/agent\n/space none\n/skills\nafter\n");

        Assert.Contains($"work  Test space. [lead: reviewer] [{folder}]\n", _screen.Text);
        Assert.Contains($"(A new chat in the space work, working in {folder}, with the agent reviewer.)", _screen.Text);
        Assert.Contains("(A new chat in no space.)", _screen.Text);
        // Listed inside the space only: the second /skills is in no space.
        Assert.Equal(1, Regex.Count(_screen.Text, "oncall  Reads the notes."));
        Assert.Contains("(There are no skills.", _screen.Text);
        Assert.Contains("reviewer  Reviews.", _screen.Text);
        var before = await SummaryOfAsync(ConversationWith("before"));
        var inside = await SummaryOfAsync(ConversationWith("inside"));
        var after = await SummaryOfAsync(ConversationWith("after"));
        Assert.Null(before.SpaceId);
        Assert.NotNull(inside.SpaceId);
        Assert.Equal(folder, inside.WorkingDirectory);
        Assert.Equal((null, null, _host.Paths.Home), (after.SpaceId, after.AgentId, after.WorkingDirectory));
    }

    [Fact]
    public async Task A_chat_started_in_a_space_without_a_folder_works_in_its_files_and_says_so_when_resumed_after_the_space_is_gone()
    {
        AddSpace("home", "");
        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));
        var space = await SpaceListing.FindAsync(service, "home", _deadline.Token);
        _model.Answer("hello", "Hi.");

        await ChatAsync(_host.Service.Address, "hello\n", space: space);
        var chat = ConversationWith("hello");
        await ChatAsync(_host.Service.Address, "", resume: chat);
        Directory.Delete(Path.Combine(_host.Paths.SpacesDirectory, "home"), recursive: true);
        await ChatAsync(_host.Service.Address, "", resume: chat);

        var files = _host.Paths.FilesDirectoryOf("home");
        Assert.Contains($"(In the space home, working in {files}.)", _screen.Text);
        Assert.Contains("(Space: home.)", _screen.Text);
        Assert.Contains("(Its space can no longer be read, so nothing of it applies and no tool runs without your yes.)", _screen.Text);
        var summary = await SummaryOfAsync(chat);
        Assert.Equal((space.Id, files), (summary.SpaceId, summary.WorkingDirectory));
    }

    [Fact]
    public async Task A_space_that_does_not_exist_or_cannot_be_worked_in_is_reported_and_the_chat_goes_on()
    {
        AddSpace("work", "working_folder: " + Path.Combine(_host.Paths.Home, "gone") + "\n");
        _model.Answer("still here", "Yes.");

        await ChatAsync(_host.Service.Address, "/space nowhere\n/space work\nstill here\n");

        Assert.Contains("(There is no space named nowhere. The spaces are: work.)", _screen.Text);
        Assert.Contains("which is not a folder on this computer", _screen.Text);
        Assert.Contains("> Yes.", _screen.Text);
        Assert.Null((await SummaryOfAsync(ConversationWith("still here"))).SpaceId);
    }

    [Fact]
    public async Task Agent_with_a_spaces_name_starts_a_chat_in_that_space()
    {
        AddSpace("work", "");
        AddSpaceFile("work", "agents/reviewer/AGENT.md", "---\nname: reviewer\ndescription: Reviews.\n---\n");
        _model.Answer("look", "Fine.");

        await ChatAsync(_host.Service.Address, "/agent work:reviewer\nlook\n");

        Assert.Contains("(A new chat in the space work with the agent reviewer.)", _screen.Text);
        var summary = await SummaryOfAsync(ConversationWith("look"));
        Assert.NotNull(summary.SpaceId);
        Assert.NotNull(summary.AgentId);
    }

    private void AddSpace(string name, string front) =>
        AddSpaceFile(name, "SPACE.md", $"---\nname: {name}\ndescription: Test space.\n{front}---\n");

    private void AddSpaceFile(string space, string relative, string text)
    {
        var file = Path.Combine(_host.Paths.SpacesDirectory, space, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    private async Task<ConversationSummary> SummaryOfAsync(Guid conversationId)
    {
        using var client = new HttpClient { BaseAddress = _host.Service.Address };
        client.DefaultRequestHeaders.Authorization = new("Bearer", _host.Token);
        return (await client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(conversationId), _deadline.Token))!.Summary;
    }

    private Guid ConversationWith(string text)
    {
        using var database = new Database(_host.Paths.DatabaseFile);
        using var connection = database.Open();
        return connection.ExecuteScalar<Guid>(
            "SELECT conversation_id FROM messages WHERE content = @text AND role = 'user'", new { text });
    }

    private static Task<string?> NoQuestions(CancellationToken cancellationToken) =>
        throw new InvalidOperationException("Nothing was expected to need approval.");

    /// <summary>A model that reads a file outside the chat's folder twice, and then answers.</summary>
    private async Task<(ListedModel Model, string File)> ReadingOutsideAsync()
    {
        // Beside the home and config folders, so that it is outside the working folder and not one of Enkidu's own.
        var file = Path.Combine(Path.GetDirectoryName(_host.Paths.Home)!, "other\u202Ecodename.txt");
        var arguments = JsonSerializer.Serialize(new { path = file });
        var model = new ListedModel(
            [ListedModel.Calls("1", "read_file", arguments), new ReplyEnd("tool_calls", null)],
            [ListedModel.Calls("2", "read_file", arguments), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("Done."));
        await _host.StartAsync(model);
        System.IO.File.WriteAllText(file, "heron");
        return (model, file);
    }

    private async Task WaitForCompletionAsync()
    {
        using var database = new Database(_host.Paths.DatabaseFile);
        using var connection = database.Open();
        while (connection.ExecuteScalar<long>("SELECT COUNT(*) FROM turns WHERE status = 'completed'") == 0)
        {
            await Task.Delay(20, _deadline.Token);
        }
    }

    /// <summary>What the chat has written, readable while it is still writing.</summary>
    private sealed class Screen : TextWriter
    {
        private readonly StringBuilder _text = new();

        public Screen() => NewLine = "\n";

        public override Encoding Encoding => Encoding.UTF8;

        public string Text
        {
            get
            {
                lock (_text)
                {
                    return _text.ToString();
                }
            }
        }

        public override void Write(char value)
        {
            lock (_text)
            {
                _text.Append(value);
            }
        }

        public void Clear()
        {
            lock (_text)
            {
                _text.Clear();
            }
        }

        public async Task ShowsAsync(string expected, CancellationToken cancellationToken)
        {
            while (!Text.Contains(expected))
            {
                await Task.Delay(20, cancellationToken);
            }
        }
    }
}
