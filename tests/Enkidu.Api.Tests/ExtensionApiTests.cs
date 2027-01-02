using System.CommandLine;
using System.Net.Http.Json;
using Enkidu.Cli;
using Enkidu.Contracts;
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
