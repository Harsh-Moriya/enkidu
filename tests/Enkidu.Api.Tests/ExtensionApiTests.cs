using System.CommandLine;
using System.Net.Http.Json;
using Enkidu.Cli;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class ExtensionApiTests : IAsyncLifetime
{
    private static readonly string Version = typeof(Core.EnkiduPaths).Assembly.GetName().Version!.ToString(3);

    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task The_service_lists_what_it_loaded_and_why_it_left_one_out()
    {
        InstalledExtension.Put(_host.Paths, "greeter");
        Directory.CreateDirectory(Path.Combine(_host.Paths.ExtensionsDirectory, "empty"));
        await _host.StartAsync();

        var listed = (await ListAsync()).Items;

        Assert.Equal(["empty", "greeter"], listed.Select(extension => extension.Name));
        Assert.Equal("There is no empty.dll in the folder.", listed[0].Problem);
        Assert.Null(listed[1].Problem);
        Assert.Equal(new ExtensionLine("Greeting", "hello"), Assert.Single(listed[1].Lines));
    }

    [Fact]
    public async Task A_broken_extension_does_not_stop_the_service()
    {
        File.WriteAllText(Path.Combine(InstalledExtension.Put(_host.Paths, "failing"), "fail"), "");
        await _host.StartAsync(new ListedModel(ListedModel.Says("Hello")));
        var chat = await _host.CreateConversationAsync();

        using var stream = await _host.FollowAsync(chat);
        await _host.PostAsync(chat, "Hi");
        var events = await stream.UntilAsync(EventTypes.TurnCompleted);

        Assert.Equal(TurnStatuses.Completed, ApiTestHost.Data<TurnCompletedData>(events[^1]).Status);
        Assert.Equal("It could not start: It was told to fail.", Assert.Single((await ListAsync()).Items).Problem);
    }

    [Fact]
    public async Task The_terminal_prints_the_list()
    {
        InstalledExtension.Put(_host.Paths, "greeter");
        File.WriteAllText(Path.Combine(InstalledExtension.Put(_host.Paths, "x"), "fail"), "");
        await _host.StartAsync();

        var printed = await PrintedAsync();

        Assert.Equal(
            [$"greeter  {Version}  loaded", "  Greeting: hello", "x        It could not start: It was told to fail."], printed);
    }

    [Fact]
    public async Task With_none_the_terminal_says_where_one_would_go()
    {
        await _host.StartAsync();

        // Made at the start, so that there is a folder to keep confined chats out of.
        Assert.True(Directory.Exists(_host.Paths.ExtensionsDirectory));

        Assert.Equal([$"No extensions. One is a folder in {_host.Paths.ExtensionsDirectory}."], await PrintedAsync());
    }

    [Fact]
    public void The_extensions_folder_is_among_what_confined_chats_are_kept_from() =>
        Assert.Contains("the extensions folder", InstalledFiles.Of("the program", "the extensions folder", _ => null));

    [Fact]
    public async Task Its_models_are_listed_and_answer_a_chat()
    {
        InstalledExtension.Providing(_host.Paths, "parrot", "parrot");
        await StartWithProvidersAsync();

        var listed = await _host.Client.GetFromJsonAsync<ModelList>(ApiV1.Models, Cancellation);
        var chat = await ChatOnAsync("parrot:one");
        var events = await SayAsync(chat, "Say this back");

        Assert.Equal(
            ["parrot:one", "parrot:two"],
            listed!.Items.Where(model => model.Provider == "parrot" && model.Available).Select(model => model.Id));
        Assert.Equal(TurnStatuses.Completed, ApiTestHost.Data<TurnCompletedData>(events[^1]).Status);
        // What was said is sent with when it was said in front of it.
        Assert.EndsWith(
            "Say this back",
            string.Concat(events.Where(entry => entry.Type == EventTypes.MessageDelta).Select(entry => ApiTestHost.Data<MessageDeltaData>(entry).Text)));
    }

    [Fact]
    public async Task A_list_that_throws_leaves_the_other_models_listed()
    {
        File.WriteAllText(Path.Combine(InstalledExtension.Providing(_host.Paths, "parrot", "parrot"), "nolist"), "");
        InstalledExtension.Providing(_host.Paths, "macaw", "macaw");
        await StartWithProvidersAsync();

        var listed = await _host.Client.GetFromJsonAsync<ModelList>(ApiV1.Models, Cancellation);

        Assert.Contains(listed!.Items, model => model.Id == "macaw:one");
        Assert.DoesNotContain(listed.Items, model => model.Provider == "parrot");
    }

    [Fact]
    public async Task Models_that_cannot_be_used_now_are_listed_as_such()
    {
        File.WriteAllText(Path.Combine(InstalledExtension.Providing(_host.Paths, "parrot", "parrot"), "unavailable"), "");
        await StartWithProvidersAsync();

        var listed = await _host.Client.GetFromJsonAsync<ModelList>(ApiV1.Models, Cancellation);

        Assert.Equal(
            [("parrot:one", false), ("parrot:two", false)],
            listed!.Items.Where(model => model.Provider == "parrot").Select(model => (model.Id, model.Available)));
    }

    [Fact]
    public async Task Without_the_extension_a_chat_on_its_model_fails_with_unknown_provider()
    {
        var folder = InstalledExtension.Providing(_host.Paths, "parrot", "parrot");
        await StartWithProvidersAsync();
        var chat = await ChatOnAsync("parrot:one");
        await _host.StopAsync();
        Directory.Delete(folder, recursive: true);
        await StartWithProvidersAsync();

        var events = await SayAsync(chat, "Hi");

        var ended = ApiTestHost.Data<TurnCompletedData>(events[^1]);
        Assert.Equal(TurnStatuses.Failed, ended.Status);
        Assert.Equal(TurnErrorCodes.UnknownProvider, ended.Error?.Code);
    }

    [Fact]
    public async Task A_task_with_a_limit_runs_on_a_model_the_extension_says_it_can_price()
    {
        InstalledExtension.Providing(_host.Paths, "parrot", "parrot");
        Directory.CreateDirectory(_host.Paths.TasksDirectoryOf(null));
        File.WriteAllText(_host.Paths.ConfigFile, "sandbox:\n  mode: off\nmodel:\n  default: parrot:one\n");
        File.WriteAllText(
            Path.Combine(_host.Paths.TasksDirectoryOf(null), "tidy.md"), "---\nname: tidy\ntitle: Tidy up\ncap_usd: 3\n---\nSort it.");
        await StartWithProvidersAsync();

        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("tidy"), content: null, Cancellation);
        TaskInfo task;
        do
        {
            await Task.Delay(50, Cancellation);
            task = (await _host.Client.GetFromJsonAsync<TaskList>(ApiV1.Tasks, Cancellation))!.Items.Single();
        }
        while (task.LastRun?.Status is not (TaskRunStatuses.Completed or TaskRunStatuses.Failed or TaskRunStatuses.Stopped));

        Assert.Equal(TaskRunStatuses.Completed, task.LastRun.Status);
    }

    [Fact]
    public async Task A_task_is_run_by_the_extensions_runner()
    {
        InstalledExtension.Running(_host.Paths, "echo", "echo");
        Directory.CreateDirectory(_host.Paths.TasksDirectoryOf(null));
        File.WriteAllText(
            Path.Combine(_host.Paths.TasksDirectoryOf(null), "tidy.md"),
            $"---\nname: tidy\ntitle: Tidy up\nrunner: echo\nfolder: '{_host.Paths.Home}'\n---\nSort it");
        await _host.StartAsync();

        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("tidy"), content: null, Cancellation);
        TaskInfo task;
        do
        {
            await Task.Delay(50, Cancellation);
            task = (await _host.Client.GetFromJsonAsync<TaskList>(ApiV1.Tasks, Cancellation))!.Items.Single();
        }
        while (task.LastRun?.Status is not (TaskRunStatuses.Completed or TaskRunStatuses.Failed or TaskRunStatuses.Stopped));
        var chat = await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(task.LastRun.ConversationId!.Value), Cancellation);

        Assert.Equal(TaskRunStatuses.Completed, task.LastRun.Status);
        Assert.Equal($"Sort it in {_host.Paths.Home}", chat!.Messages[^1].Content);
        Assert.Contains(new RunnerInfo("echo", "Echo"), (await ListAsync()).Runners);
    }

    [Fact]
    public async Task A_runner_can_offer_tools_to_a_program_and_the_token_opens_nothing_else()
    {
        InstalledExtension.Running(_host.Paths, "echo", "echo");
        Directory.CreateDirectory(_host.Paths.TasksDirectoryOf(null));
        File.WriteAllText(
            Path.Combine(_host.Paths.TasksDirectoryOf(null), "tools.md"),
            $"---\nname: tools\ntitle: Tools\nrunner: echo\nfolder: '{_host.Paths.Home}'\n---\ntools");
        await _host.StartAsync();

        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("tools"), content: null, Cancellation);
        TaskInfo task;
        do
        {
            await Task.Delay(50, Cancellation);
            task = (await _host.Client.GetFromJsonAsync<TaskList>(ApiV1.Tasks, Cancellation))!.Items.Single();
        }
        while (task.LastRun?.Status is not (TaskRunStatuses.Completed or TaskRunStatuses.Failed or TaskRunStatuses.Stopped));

        Assert.Equal((TaskRunStatuses.Completed, null), (task.LastRun.Status, task.LastRun.Reason));
        var chat = await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(task.LastRun.ConversationId!.Value), Cancellation);
        Assert.Equal("tools=ping;answer=ping answered;api=401;wrong=401;none=401", chat!.Messages[^1].Content);
    }

    // The models of a running service come from the providers only when no test model and no test catalog stand in for them.
    // OpenRouter lists its models without a key, so it is pointed where nothing listens.
    private Task StartWithProvidersAsync() => _host.StartAsync(
        environment: name => name == ProviderTable.OpenRouter.AddressVariable ? "http://127.0.0.1:1/" : null, realCatalog: true);

    private async Task<Guid> ChatOnAsync(string model)
    {
        var chat = await _host.CreateConversationAsync();
        using var response = await _host.Client.PatchAsJsonAsync(
            ApiV1.Conversation(chat), new UpdateConversationRequest(Model: model), Cancellation);
        response.EnsureSuccessStatusCode();
        return chat;
    }

    private async Task<List<ConversationEvent>> SayAsync(Guid chat, string message)
    {
        using var stream = await _host.FollowAsync(chat);
        await _host.PostAsync(chat, message);
        return await stream.UntilAsync(EventTypes.TurnCompleted);
    }

    private async Task<ExtensionList> ListAsync() =>
        (await _host.Client.GetFromJsonAsync<ExtensionList>(ApiV1.Extensions, Cancellation))!;

    private async Task<string[]> PrintedAsync()
    {
        var installation = new Installation(
            () => new ServiceEndpoint(_host.Service.Address, _host.Token), new Dictionary<string, string>(), "logs");
        var output = new StringWriter();
        var exitCode = await new RootCommand { ExtensionCommands.Create(installation, () => output) }
            .Parse(["extensions"])
            .InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, Cancellation);
        Assert.Equal(0, exitCode);
        return output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    }
}
