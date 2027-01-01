using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Models;
using Enkidu.Service;
using Enkidu.Core.Storage;
using Enkidu.Core.Tests;

namespace Enkidu.EndToEnd.Tests;

public sealed class ChatTests : IAsyncLifetime
{
    private const string Reply = "A reply from the stand-in, héllo ✓";

    private readonly TemporaryHome _home = new();
    private readonly int _port = FreePort();
    private readonly StubOpenRouter _openRouter = new(FreePort(), Reply);
    private readonly CancellationTokenSource _deadline =
        CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

    private string Root => Path.GetDirectoryName(_home.Paths.Home)!;

    public ValueTask InitializeAsync()
    {
        _deadline.CancelAfter(TimeSpan.FromSeconds(60));
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.ConfigFile, $"service:\n  port: {_port}\n");
        File.WriteAllText(_home.Paths.InstructionsFile, "Mind the cedar.");
        return ValueTask.CompletedTask;
    }

    // A service started by a chat is nobody's child here, so a failed test must hunt it down.
    public async ValueTask DisposeAsync()
    {
        if (await FindServiceAsync(CancellationToken.None) is { } service)
        {
            using var process = Process.GetProcessById(service.ProcessId);
            process.Kill();
            await process.WaitForExitAsync(CancellationToken.None);
        }

        _openRouter.Dispose();
        _deadline.Dispose();
        _home.Dispose();
    }

    [Fact]
    public async Task Chat_starts_a_service_that_outlives_it_and_stop_ends_it()
    {
        // Relative folders must mean the same to the service, which runs somewhere else.
        var first = await RunAsync("héllo ✓\nagain\n/exit\n", []);

        Assert.Equal(0, first.ExitCode);
        Assert.Contains($"> {Reply}", first.Output);
        // The service was given the key and the address, and sends what was said before with each message.
        var (authorization, body) = _openRouter.Requests.Last(request => !request.Body.Contains("You write titles", StringComparison.Ordinal));
        Assert.Equal("Bearer test-key", authorization);
        using var asked = JsonDocument.Parse(body);
        // The built-in model is asked not to reason, which the service reads from its settings.
        Assert.Equal("none", asked.RootElement.GetProperty("reasoning").GetProperty("effort").GetString());
        var messages = asked.RootElement.GetProperty("messages").EnumerateArray().ToArray();
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Contains("Mind the cedar.", messages[0].GetProperty("content").GetString());
        // The chat's own folder, not the service's.
        Assert.Contains($"The working folder is {Root},", messages[0].GetProperty("content").GetString());
        Assert.Equal("read_file", asked.RootElement.GetProperty("tools")[0].GetProperty("function").GetProperty("name").GetString());
        var said = messages[1..].Select(m => m.GetProperty("content").GetString()!).ToArray();
        Assert.StartsWith("[Sent ", said[0]);
        // Each message to the model opens with a line saying when it was sent, which is left off here.
        Assert.Equal(["héllo ✓", Reply, "again"], said.Select(text => text.StartsWith("[Sent ", StringComparison.Ordinal) ? text[(text.IndexOf('\n') + 1)..] : text));
        Assert.Contains("Starting the enkidu service", first.Errors);
        var service = await FindServiceAsync(_deadline.Token);
        Assert.NotNull(service);

        // The end of the input, as with Ctrl+D, ends a chat too.
        var second = await RunAsync("", ["chat"]);

        Assert.Equal(0, second.ExitCode);
        Assert.Empty(second.Errors);
        Assert.Equal(service.ProcessId, (await FindServiceAsync(_deadline.Token))?.ProcessId);
        Assert.Equal("héllo ✓", QueryFirstUserMessage());

        var stop = await RunAsync("", ["stop"]);

        Assert.Equal(0, stop.ExitCode);
        Assert.StartsWith("The enkidu service has stopped.", stop.Output);
        Assert.Throws<ArgumentException>(() => Process.GetProcessById(service.ProcessId));

        var again = await RunAsync("", ["stop"]);

        Assert.Equal(0, again.ExitCode);
        Assert.StartsWith("The enkidu service is not running.", again.Output);
    }

    [Fact]
    public async Task Chats_started_at_the_same_moment_both_get_a_service()
    {
        // Both start one, and only one of the two can keep the home folder.
        var chats = await Task.WhenAll(RunAsync("", []), RunAsync("", []));
        var stop = await RunAsync("", ["stop"]);

        Assert.All(chats, chat => Assert.True(chat.ExitCode == 0, $"Exit code {chat.ExitCode}: {chat.Errors}"));
        Assert.Equal(0, stop.ExitCode);
    }

    [Fact]
    public async Task Chat_waits_for_another_service_that_is_still_starting()
    {
        // Stands for another command's service: it holds the home folder, and answers only later.
        using var held = ServiceLock.TryAcquire(_home.Paths);
        var chat = RunAsync("", []);
        // Long enough for the service the chat starts to find the home taken, and then some.
        await Task.Delay(TimeSpan.FromSeconds(5), _deadline.Token);
        held!.Dispose();
        await using var other = await EnkiduService.StartAsync(_home.Paths, _ => null, cancellationToken: _deadline.Token);

        var (exitCode, _, errors) = await chat;

        Assert.True(exitCode == 0, $"Exit code {exitCode}: {errors}");
    }

    [Fact]
    public async Task Chat_gives_up_on_a_home_folder_that_stays_taken_and_says_who_has_it()
    {
        using var held = ServiceLock.TryAcquire(_home.Paths);

        var chat = await RunAsync("", []);

        Assert.Equal(1, chat.ExitCode);
        Assert.Contains("did not answer within 10 seconds. enkidu could not run: Another enkidu service is already using", chat.Errors);
    }

    [Fact]
    public async Task Chat_and_stop_still_reach_a_service_whose_port_and_token_were_changed()
    {
        await RunAsync("/exit\n", []);
        var changed = FreePort();
        File.WriteAllText(_home.Paths.ConfigFile, $"service:\n  port: {changed}\n");
        File.WriteAllText(_home.Paths.SecretsFile, $"{Secrets.ApiTokenName}=changed-token\n");

        var chat = await RunAsync("", []);
        var stop = await RunAsync("", ["stop"]);

        Assert.Equal(0, chat.ExitCode);
        Assert.Contains($"listens on port {_port}. Run `enkidu stop` for port {changed}", chat.Errors);
        Assert.DoesNotContain("Starting", chat.Errors);
        Assert.StartsWith("The enkidu service has stopped.", stop.Output);
    }

    [Fact]
    public async Task Chat_launched_through_the_dotnet_host_can_start_the_service()
    {
        var chat = await RunAsync("/exit\n", [], EnkiduExecutable.HostedStartInfo());
        var stop = await RunAsync("", ["stop"]);

        Assert.Equal(0, chat.ExitCode);
        Assert.StartsWith("The enkidu service has stopped.", stop.Output);
    }

    [Fact]
    public async Task Chat_says_why_the_service_could_not_start()
    {
        // A file where the config directory belongs leaves the service nowhere to keep its token.
        File.WriteAllText(_home.Paths.ConfigDirectory, "");

        var chat = await RunAsync("", []);

        Assert.Equal(1, chat.ExitCode);
        Assert.Contains("enkidu: The service did not start. enkidu could not run:", chat.Errors);
    }

    [Fact]
    public async Task Usage_adds_up_the_calls_of_the_chats_had_so_far_and_refuses_what_it_cannot_read()
    {
        await RunAsync("one\n/exit\n", []);
        await RunAsync("two\n/exit\n", []);

        var byModel = await RunAsync("", ["usage", "--by", "model", "--since", "7d"]);
        var byDay = await RunAsync("", ["usage"]);
        var bad = await RunAsync("", ["usage", "--since", "lately"]);

        Assert.Equal(0, byModel.ExitCode);
        // Each chat is a reply and a title, and the stub reports 100 tokens in, 10 out and half a tenth of a cent for every call.
        Assert.Matches(@"(?m)^total\s+4\s+400\s+40\s+0\s+\$0\.0020\r?$", byModel.Output);
        Assert.Matches($@"(?m)^{DateTime.Now:yyyy-MM-dd}\s+4\s+400\s+40\s+0\s+\$0\.0020\r?$", byDay.Output);
        Assert.Equal(1, bad.ExitCode);
        Assert.Contains("--since must be", bad.Errors);
        Assert.Equal(0, (await RunAsync("", ["stop"])).ExitCode);
    }

    [Fact]
    public async Task Spaces_and_agents_are_created_changed_renamed_and_removed_from_the_command_line()
    {
        Directory.CreateDirectory(Path.Combine(Root, "code"));

        var made = await RunAsync("", ["spaces", "new", "billing", "--description", "Invoices.", "--folder", "code"]);
        var clerk = await RunAsync("", ["agents", "new", "billing:clerk", "--description", "Files.", "--tools", "read_file, shell"]);
        var led = await RunAsync("", ["spaces", "edit", "billing", "--lead", "clerk", "--unset", "folder"]);
        var renamed = await RunAsync("", ["agents", "rename", "billing:clerk", "keeper"]);
        var listed = await RunAsync("", ["spaces"]);
        var asking = await RunAsync("", ["spaces", "remove", "billing"]);
        var removed = await RunAsync("", ["spaces", "remove", "billing", "--yes"]);
        var refused = await RunAsync("", ["agents", "remove", "enkidu", "--yes"]);

        Assert.Equal([0, 0, 0, 0, 0], new[] { made, clerk, led, renamed, removed }.Select(run => run.ExitCode));
        Assert.Contains("Created the space billing, in spaces/billing/SPACE.md.", made.Output);
        // A folder is meant from where the command was typed.
        Assert.Contains($"read everything in {Path.Combine(Root, "code")} without asking.", made.Output);
        Assert.Contains("billing  Invoices. [lead: keeper]", listed.Output);
        Assert.DoesNotContain(Path.Combine(Root, "code"), listed.Output);
        Assert.Equal(1, asking.ExitCode);
        Assert.Contains("--yes", asking.Errors);
        Assert.Contains("Its folder is now removed/", removed.Output);
        Assert.Equal(1, refused.ExitCode);
        Assert.Contains("cannot be renamed or removed", refused.Errors);
        Assert.Equal(0, (await RunAsync("", ["stop"])).ExitCode);
    }

    [Fact]
    public async Task Tasks_are_added_changed_renamed_and_removed_from_the_command_line()
    {
        var added = await RunAsync("", ["tasks", "add", "report", "--title", "Weekly report", "--prompt", "Write it.", "--cron", "0 9 * * 1", "--timezone", "Europe/London"]);
        var released = await RunAsync("", ["tasks", "add", "later", "--title", "Later", "--prompt", "Do it.", "--at", "2099-01-01T09:00", "--release"]);
        var changed = await RunAsync("", ["tasks", "edit", "report", "--catch-up", "skip", "--unset", "timezone"]);
        var renamed = await RunAsync("", ["tasks", "rename", "report", "weekly"]);
        var listed = await RunAsync("", ["tasks"]);
        var asking = await RunAsync("", ["tasks", "remove", "later"]);
        var removed = await RunAsync("", ["tasks", "remove", "later", "--yes"]);
        var refused = await RunAsync("", ["tasks", "add", "weekly", "--title", "Again", "--prompt", "Again."]);

        Assert.Equal([0, 0, 0, 0, 0], new[] { added, released, changed, renamed, removed }.Select(run => run.ExitCode));
        Assert.Contains("Created the task report, in tasks/report.md. It starts held", added.Output);
        Assert.Contains("It starts released", released.Output);
        Assert.Contains("later  released  at 2099-01-01T09:00:00", listed.Output);
        Assert.Contains("weekly  held  cron 0 9 * * 1", listed.Output);
        Assert.Equal(1, asking.ExitCode);
        Assert.Contains("--yes", asking.Errors);
        Assert.Contains("Its file is now removed/", removed.Output);
        Assert.Equal(1, refused.ExitCode);
        Assert.Contains("There is already a task at tasks/weekly.md.", refused.Errors);
        Assert.Equal(0, (await RunAsync("", ["stop"])).ExitCode);
    }

    [Fact]
    public async Task Tasks_are_released_held_run_and_listed_with_their_runs_from_the_command_line()
    {
        await RunAsync("", ["tasks", "add", "tidy", "--title", "Tidy up", "--prompt", "Sort the downloads."]);
        await RunAsync("", ["tasks", "add", "weekly", "--title", "Weekly", "--prompt", "Report.", "--cron", "0 9 * * 1"]);

        var before = await RunAsync("", ["tasks", "runs", "tidy"]);
        var released = await RunAsync("", ["tasks", "release", "tidy"]);
        var timed = await RunAsync("", ["tasks", "release", "weekly"]);
        var again = await RunAsync("", ["tasks", "release", "weekly"]);
        var held = await RunAsync("", ["tasks", "hold", "weekly"]);
        var ran = await RunAsync("", ["tasks", "run", "weekly"]);
        string runs = "";
        for (var attempt = 0; attempt < 300 && !runs.Contains("completed"); attempt++)
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
            runs = (await RunAsync("", ["tasks", "runs", "weekly"])).Output;
        }

        var missing = await RunAsync("", ["tasks", "hold", "nobody"]);
        var listed = await RunAsync("", ["tasks"]);

        Assert.Contains("This task has not run.", before.Output);
        Assert.Contains("Released the task tidy. It was started.", released.Output);
        Assert.Contains("The task weekly is released already.", again.Output);
        Assert.Contains("Released the task weekly. It next runs at ", timed.Output);
        Assert.Contains("Held the task weekly.", held.Output);
        Assert.Equal(0, ran.ExitCode);
        Assert.Matches(@"(?m)^\d{4}-\d\d-\d\d \d\d:\d\d  completed(?:  spent \$[0-9.]+)?  chat [0-9a-f-]{36}\r?$", runs);
        Assert.Equal(1, missing.ExitCode);
        Assert.Contains("There is no task named nobody.", missing.Errors);
        Assert.Contains("weekly  held  cron 0 9 * * 1", listed.Output);
        Assert.Matches(@"tidy  (done|released)  no time", listed.Output);
        var questions = await RunAsync("", ["approvals"]);
        Assert.Equal((0, "No question is waiting."), (questions.ExitCode, questions.Output.Trim()));
        Assert.Equal(0, (await RunAsync("", ["stop"])).ExitCode);
    }

    [Fact]
    public async Task A_chat_is_started_in_a_space_by_naming_it_or_one_of_its_agents()
    {
        var space = Path.Combine(_home.Paths.SpacesDirectory, "work");
        var reviewer = Directory.CreateDirectory(Path.Combine(space, "agents", "reviewer")).FullName;
        File.WriteAllText(Path.Combine(space, "SPACE.md"), "---\nname: work\ndescription: The billing service.\n---\n");
        File.WriteAllText(Path.Combine(reviewer, "AGENT.md"), "---\nname: reviewer\ndescription: Reviews.\n---\n");

        var listed = await RunAsync("", ["spaces"]);
        var named = await RunAsync("one\n/exit\n", ["--space", "work"]);
        var byAgent = await RunAsync("two\n/exit\n", ["chat", "--agent", "work:reviewer"]);
        var resumed = await RunAsync("", ["--space", "work", "--resume"]);

        Assert.Contains("work  The billing service.", listed.Output);
        Assert.Contains($"(In the space work, working in {_home.Paths.FilesDirectoryOf("work")}.)", named.Output);
        Assert.Contains($"(In the space work, working in {_home.Paths.FilesDirectoryOf("work")}, with the agent reviewer.)", byAgent.Output);
        Assert.Equal(1, resumed.ExitCode);
        Assert.Contains("--space starts a new chat", resumed.Errors);
        Assert.Equal(0, (await RunAsync("", ["stop"])).ExitCode);
    }

    [Fact]
    public async Task Earlier_chats_are_listed_found_renamed_exported_resumed_archived_and_deleted()
    {
        await RunAsync("pumpkin soup\n/exit\n", []);

        var listed = await RunAsync("", ["chats", "list"]);
        Assert.Equal((0, listed.Output), await RunAsync("", ["chats"]) is var bare ? (bare.ExitCode, bare.Output) : default);
        var id = listed.Output.Split("  ")[0];
        Assert.Equal(0, listed.ExitCode);
        Assert.Matches("^[0-9a-f]{8}$", id);
        Assert.Contains("pumpkin soup", (await RunAsync("", ["chats", "search", "PUMPKIN", "sou"])).Output);
        Assert.Contains("No chat matches.", (await RunAsync("", ["chats", "search", "zucchini"])).Output);
        var noWords = await RunAsync("", ["chats", "search", "--", "--"]);
        Assert.Equal(1, noWords.ExitCode);
        Assert.Contains("at least one word", noWords.Errors);

        var renamed = await RunAsync("", ["chats", "rename", id, "Soup", "notes"]);
        Assert.Contains("Renamed to \"Soup notes\".", renamed.Output);
        var file = Path.Combine(Root, "soup.md");
        var exported = await RunAsync("", ["chats", "export", id, "--output", file]);
        Assert.Equal(0, exported.ExitCode);
        var markdown = File.ReadAllText(file);
        Assert.StartsWith("# Soup notes\n", markdown);
        Assert.Contains($"## You\n\npumpkin soup\n\n## Enkidu\n\n{Reply}\n", markdown);
        var again = await RunAsync("", ["chats", "export", id, "--output", file]);
        Assert.Equal(1, again.ExitCode);
        Assert.Contains("already exists", again.Errors);
        Assert.Contains("# Soup notes", (await RunAsync("", ["chats", "export", id])).Output);

        var resumed = await RunAsync("more soup\n/exit\n", ["chat", "--resume", id]);
        Assert.Equal(0, resumed.ExitCode);
        Assert.StartsWith(
            $"Type a message. /help lists the commands, and /exit leaves.\nResuming: Soup notes\n> pumpkin soup\n{Reply}\n> {Reply}\n",
            resumed.Output.Replace("\r\n", "\n"));
        var asked = _openRouter.Requests.Last(request => !request.Body.Contains("You write titles", StringComparison.Ordinal)).Body;
        Assert.Contains("pumpkin soup", asked);
        Assert.Contains("more soup", asked);
        var latest = await RunAsync("/exit\n", ["--resume"]);
        Assert.Contains("Resuming: Soup notes", latest.Output);

        Assert.Contains("Archived", (await RunAsync("", ["chats", "archive", id])).Output);
        Assert.Contains("There are no chats.", (await RunAsync("", ["chats", "list"])).Output);
        Assert.Contains("[archived]", (await RunAsync("", ["chats", "list", "--archived"])).Output);
        var both = await RunAsync("", ["chats", "list", "--archived", "--all"]);
        Assert.Equal(1, both.ExitCode);
        Assert.Contains("not both", both.Errors);
        await RunAsync("", ["chats", "unarchive", id]);
        Assert.Contains("Soup notes", (await RunAsync("", ["chats", "list"])).Output);

        var asking = await RunAsync("", ["chats", "delete", id]);
        Assert.Equal(1, asking.ExitCode);
        Assert.Contains("--yes", asking.Errors);
        Assert.Contains("Deleted", (await RunAsync("", ["chats", "delete", id, "--yes"])).Output);
        Assert.Contains("There are no chats.", (await RunAsync("", ["chats", "list", "--all"])).Output);
        var gone = await RunAsync("", ["chats", "rename", id, "x"]);
        Assert.Equal(1, gone.ExitCode);
        Assert.Contains("No chat has an id ending in", gone.Errors);
        Assert.Equal(0, (await RunAsync("", ["stop"])).ExitCode);
    }

    [Fact]
    public async Task Models_are_listed_and_a_chat_is_given_a_model_and_level_that_it_keeps_when_resumed()
    {
        // The models of the claude program are listed whether or not it is installed here.
        Assert.Contains("claude:haiku", (await RunAsync("", ["models", "claude"])).Output);
        var listed = await RunAsync("", ["models", "openrouter"]);
        Assert.Equal(0, listed.ExitCode);
        var lines = listed.Output.Replace("\r\n", "\n").TrimEnd().Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.Equal(
            "openrouter:deepseek/deepseek-v4.1-flash  1M  $0.0503/$0.48  reasoning: off,low,high  [default]",
            lines[0]);
        Assert.Equal("openrouter:vendor/thinker  200K  $2/$10  reasoning: low,high (always on)", lines[1]);
        Assert.Contains("vendor/thinker", (await RunAsync("", ["models", "THINK"])).Output);
        Assert.Contains("No model matches.", (await RunAsync("", ["models", "talker"])).Output);

        var chat = await RunAsync("hello\n/exit\n", ["chat", "--model", "vendor/thinker", "--reasoning", "high"]);
        Assert.Equal(0, chat.ExitCode);
        Assert.Contains("(Model: openrouter:vendor/thinker, reasoning: high. From the next message.)", chat.Output);
        var sent = _openRouter.Requests.Last(request => !request.Body.Contains("You write titles", StringComparison.Ordinal)).Body;
        using var asked = JsonDocument.Parse(sent);
        Assert.Equal("vendor/thinker", asked.RootElement.GetProperty("model").GetString());
        Assert.Equal("high", asked.RootElement.GetProperty("reasoning").GetProperty("effort").GetString());

        var resumed = await RunAsync("/model\n/exit\n", ["--resume"]);
        Assert.Contains("(Model: openrouter:vendor/thinker, reasoning: high.)", resumed.Output);
        Assert.Contains("Model: openrouter:vendor/thinker\n", resumed.Output.Replace("\r\n", "\n"));

        var unknown = await RunAsync("", ["chat", "--model", "vendor/nothing"]);
        Assert.Equal(1, unknown.ExitCode);
        Assert.Contains("There is no model \"vendor/nothing\".", unknown.Errors);
        var refused = await RunAsync("", ["chat", "--model", "vendor/thinker", "--reasoning", "off"]);
        Assert.Equal(1, refused.ExitCode);
        Assert.Contains("accepts these reasoning levels: low, high", refused.Errors);
        Assert.Equal(0, (await RunAsync("", ["stop"])).ExitCode);
    }

    [Fact]
    public async Task A_key_stored_by_providers_add_is_what_the_next_reply_is_sent_with_and_the_service_keeps_running()
    {
        const string key = "sk-or-v1-stored-by-the-app";

        var without = await RunAsync("hello\n/exit\n", [], key: null);
        Assert.Contains("enkidu providers add openrouter", without.Output);
        Assert.DoesNotContain(_openRouter.Requests, request => !request.Body.Contains("You write titles", StringComparison.Ordinal));
        var service = await FindServiceAsync(_deadline.Token);

        var added = await RunAsync($"{key}\n", ["providers", "add", "openrouter", "--key-stdin"], key: null);
        var listed = await RunAsync("", ["providers"], key: null);
        var chat = await RunAsync("hello\n/exit\n", [], key: null);

        Assert.Equal(0, added.ExitCode);
        Assert.DoesNotContain(key, added.Output + added.Errors + listed.Output);
        Assert.Contains("openrouter  key set in secrets.env", listed.Output);
        Assert.Contains($"> {Reply}", chat.Output);
        Assert.Equal($"Bearer {key}", _openRouter.Requests.Last(request => !request.Body.Contains("You write titles", StringComparison.Ordinal)).Authorization);
        Assert.Equal(service!.ProcessId, (await FindServiceAsync(_deadline.Token))!.ProcessId);

        Assert.Equal(0, (await RunAsync("", ["providers", "remove", "openrouter", "--yes"], key: null)).ExitCode);
        Assert.Contains("no key", (await RunAsync("", ["providers"], key: null)).Output);
        Assert.Equal(0, (await RunAsync("", ["stop"])).ExitCode);
    }

    [Fact]
    public async Task A_model_of_another_provider_is_listed_once_its_key_is_stored_and_asked_with_that_key()
    {
        const string key = "mistral-key-0123456789";
        var stand = new Dictionary<string, string> { [ProviderTable.Find("mistral")!.AddressVariable] = _openRouter.Address };

        var before = await RunAsync("", ["models", "mistral"], environment: stand);
        var added = await RunAsync($"{key}\n", ["providers", "add", "mistral", "--key-stdin"], environment: stand);
        var listed = await RunAsync("", ["models", "mistral"], environment: stand);
        var chat = await RunAsync("hello\n/exit\n", ["chat", "--model", "mistral:vendor/thinker"], environment: stand);

        Assert.Contains("No model matches.", before.Output);
        Assert.Equal(0, added.ExitCode);
        Assert.Contains("set model.default to mistral:<model>", added.Output);
        Assert.Contains("mistral:vendor/thinker", listed.Output);
        Assert.DoesNotContain("$", listed.Output);
        Assert.Contains($"> {Reply}", chat.Output);
        var sent = _openRouter.Requests.Last(request => !request.Body.Contains("You write titles", StringComparison.Ordinal));
        Assert.Equal($"Bearer {key}", sent.Authorization);
        using var asked = JsonDocument.Parse(sent.Body);
        Assert.Equal("vendor/thinker", asked.RootElement.GetProperty("model").GetString());
        Assert.True(asked.RootElement.GetProperty("stream_options").GetProperty("include_usage").GetBoolean());
        Assert.Equal(0, (await RunAsync("", ["stop"])).ExitCode);
    }

    [Fact]
    public async Task A_model_of_Anthropic_is_listed_with_what_its_API_says_and_asked_with_the_key_in_the_header_it_takes()
    {
        const string key = "sk-ant-test-0123456789";
        var stand = new Dictionary<string, string> { [ProviderTable.Find(ProviderTable.AnthropicName)!.AddressVariable] = _openRouter.Address };

        var added = await RunAsync($"{key}\n", ["providers", "add", "anthropic", "--key-stdin"], environment: stand);
        var listed = await RunAsync("", ["models", "anthropic"], environment: stand);
        var chat = await RunAsync("hello\n/exit\n", ["chat", "--model", "anthropic:claude-sonnet-5-5"], environment: stand);

        Assert.Equal(0, added.ExitCode);
        Assert.Contains("anthropic:claude-sonnet-5-5", listed.Output);
        Assert.Contains("[images]", listed.Output);
        Assert.Contains($"> {Reply}", chat.Output);
        var sent = _openRouter.Requests.Last(request => !request.Body.Contains("You write titles", StringComparison.Ordinal));
        Assert.Equal(key, sent.Authorization);
        using var asked = JsonDocument.Parse(sent.Body);
        Assert.Equal("claude-sonnet-5-5", asked.RootElement.GetProperty("model").GetString());
        Assert.True(asked.RootElement.GetProperty("stream").GetBoolean());
        Assert.Equal(0, (await RunAsync("", ["stop"])).ExitCode);
    }

    [Fact]
    public async Task A_move_leaves_the_old_home_off_and_its_file_opens_in_another_with_the_code()
    {
        await RunAsync("héllo ✓\n/exit\n", []);
        var token = File.ReadAllText(_home.Paths.SecretsFile);
        var file = Path.Combine(Root, "move.zip");

        // Refused before anything is touched: a folder that is not there, and the folder that goes into the file.
        foreach (var (target, said) in new[]
        {
            (Path.Combine(Root, "absent", "move.zip"), "cannot be written"),
            (Path.Combine(_home.Paths.Home, "files", "move.zip"), "inside the home folder"),
        })
        {
            var unfit = await RunAsync("", ["move", "--output", target]);
            Assert.Equal(1, unfit.ExitCode);
            Assert.Contains(said, unfit.Errors);
            Assert.DoesNotContain("has stopped", unfit.Output);
            Assert.NotNull(await FindServiceAsync(_deadline.Token));
            Assert.False(File.Exists(_home.Paths.MovedFile));
        }

        var moved = await RunAsync("", ["move", "--output", file]);

        Assert.Equal(0, moved.ExitCode);
        Assert.Contains("The enkidu service has stopped.", moved.Output);
        var code = Regex.Match(moved.Output, "[0-9A-Z]{4}(-[0-9A-Z]{4}){3}").Value;
        Assert.NotEmpty(code);
        Assert.Null(await FindServiceAsync(_deadline.Token));
        foreach (var command in new[] { "chat", "serve" })
        {
            var refused = await RunAsync("", [command]);
            Assert.Equal(1, refused.ExitCode);
            Assert.Contains("was moved to another computer", refused.Errors);
            // Said at once, without an attempt to start a service.
            Assert.DoesNotContain("Starting the enkidu service", refused.Errors);
        }

        var elsewhere = new Dictionary<string, string>
        {
            ["ENKIDU_HOME"] = Path.Combine("new", "home"),
            ["ENKIDU_CONFIG_DIR"] = Path.Combine("new", "config"),
        };
        var newSecrets = Path.Combine(Root, "new", "config", "secrets.env");
        var wrong = await RunAsync("0000-0000-0000-0000\n", ["restore", file], environment: elsewhere);
        Assert.Equal(1, wrong.ExitCode);
        Assert.Contains("That code does not open", wrong.Errors);
        Assert.False(File.Exists(newSecrets));

        var restored = await RunAsync(code + "\n", ["restore", file], environment: elsewhere);

        Assert.Equal(0, restored.ExitCode);
        Assert.Contains("The keys came with it, in secrets.env", restored.Output);
        Assert.Equal(token, File.ReadAllText(newSecrets));

        Assert.Equal(0, (await RunAsync("", ["move", "--cancel"])).ExitCode);
        Assert.Equal(0, (await RunAsync("", ["chat"])).ExitCode);
        Assert.Equal(0, (await RunAsync("", ["stop"])).ExitCode);
    }

    private async Task<(int ExitCode, string Output, string Errors)> RunAsync(
        string typed,
        string[] arguments,
        ProcessStartInfo? startInfo = null,
        string? key = "test-key",
        IReadOnlyDictionary<string, string>? environment = null)
    {
        startInfo ??= EnkiduExecutable.StartInfo(arguments);
        startInfo.WorkingDirectory = Root;
        startInfo.Environment["ENKIDU_HOME"] = Path.GetFileName(_home.Paths.Home);
        startInfo.Environment["ENKIDU_CONFIG_DIR"] = Path.GetFileName(_home.Paths.ConfigDirectory);
        startInfo.Environment.Remove(Secrets.ApiTokenName);
        // Both set for every run, so that no test can reach the real provider with a real key.
        if (key is null)
        {
            startInfo.Environment.Remove(ProviderTable.OpenRouterKeyName);
        }
        else
        {
            startInfo.Environment[ProviderTable.OpenRouterKeyName] = key;
        }

        startInfo.Environment[EnkiduService.OpenRouterAddressVariable] = _openRouter.Address;
        // The others lead nowhere unless a test says where, and carry no key from the environment this runs in.
        foreach (var provider in ProviderTable.All.Skip(1))
        {
            startInfo.Environment[provider.AddressVariable] = "http://127.0.0.1:1/";
            if (provider.KeyName is { } keyName)
            {
                startInfo.Environment.Remove(keyName);
            }
        }

        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            startInfo.Environment[name] = value;
        }

        startInfo.RedirectStandardInput = true;
        startInfo.StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        startInfo.StandardOutputEncoding = Encoding.UTF8;
        using var process = Process.Start(startInfo)!;
        try
        {
            await process.StandardInput.WriteAsync(typed);
            process.StandardInput.Close();
            // Reading to the end also shows that a service left running holds neither pipe open.
            var output = process.StandardOutput.ReadToEndAsync(_deadline.Token);
            var errors = process.StandardError.ReadToEndAsync(_deadline.Token);
            await process.WaitForExitAsync(_deadline.Token);
            return (process.ExitCode, await output, await errors);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
    }

    private async Task<ServiceStatus?> FindServiceAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_home.Paths.SecretsFile))
        {
            return null;
        }

        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{_port}") };
        client.DefaultRequestHeaders.Authorization = new("Bearer", new Secrets(_home.Paths, _ => null).Find(Secrets.ApiTokenName));
        try
        {
            return await client.GetFromJsonAsync<ServiceStatus>(ApiV1.Status, cancellationToken);
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    private string QueryFirstUserMessage()
    {
        using var database = new Database(_home.Paths.DatabaseFile);
        using var connection = database.Open();
        return connection.QueryFirst<string>("SELECT content FROM messages WHERE role = 'user' ORDER BY rowid");
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
