using System.Text.Json;
using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Conversations;
using Enkidu.Core.Files;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;
using static Enkidu.Core.Tests.ListedModel;

namespace Enkidu.Core.Tests;

public sealed class FileRecordingTests : IAsyncLifetime
{
    private readonly TemporaryStore _store = new();
    private readonly List<TurnRunner> _runners = [];
    private readonly List<Exception> _failures = [];
    private readonly FileCatalog _catalog;

    public FileRecordingTests() => _catalog = new FileCatalog(_store.Paths, _store.Database, TimeProvider.System, _failures.Add);

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var runner in _runners)
        {
            await runner.StopAsync();
        }

        Assert.Empty(_failures);
        _store.Dispose();
    }

    [Fact]
    public async Task A_file_the_agent_writes_and_then_edits_in_a_files_folder_is_recorded_for_the_chat()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_store.Paths.FilesDirectory, "job")).FullName;
        var chat = _store.Conversations.Create(null, folder).Id;
        var model = new ListedModel(
            [Calls("1", "write_file", Json(new { path = "draft.md", content = "hello world\n" }))],
            [Calls("2", "edit_file", Json(new { path = "draft.md", old_text = "world", new_text = "there, friend" }))],
            Says("Done."));

        await AnswerAsync(model, chat);

        var file = Assert.Single(_catalog.List(new FileFilter(ConversationId: chat)));
        Assert.Equal("files/job/draft.md", file.Path);
        Assert.Equal("hello there, friend\n".Length, file.SizeBytes);
        Assert.Equal(FileStates.Present, file.State);
    }

    [Fact]
    public async Task A_file_the_agent_only_writes_is_recorded_for_the_chat()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_store.Paths.FilesDirectory, "job")).FullName;
        var chat = _store.Conversations.Create(null, folder).Id;
        var model = new ListedModel([Calls("1", "write_file", Json(new { path = "draft.md", content = "hello\n" })), new ReplyEnd("tool_calls", null)], Says("Done."));

        await AnswerAsync(model, chat);

        Assert.Equal("files/job/draft.md", Assert.Single(_catalog.List(new FileFilter(ConversationId: chat))).Path);
    }

    [Fact]
    public async Task A_file_written_outside_the_files_folders_is_not_recorded()
    {
        var folder = Directory.CreateTempSubdirectory("enkidu-work-");
        try
        {
            var chat = _store.Conversations.Create(null, folder.FullName).Id;
            var model = new ListedModel([Calls("1", "write_file", Json(new { path = "out.txt", content = "x" }))], Says("Done."));

            await AnswerAsync(model, chat);

            Assert.True(File.Exists(Path.Combine(folder.FullName, "out.txt")));
            Assert.Empty(_catalog.List(new FileFilter()));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task A_tool_that_runs_with_no_chat_records_nothing()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_store.Paths.FilesDirectory, "job")).FullName;
        var registry = new ToolRegistry(
            [WriteFileTool.Create(Sandbox.ForTests(new SandboxSettings(), [], []), _store.Paths, _catalog)],
            new Secrets(_store.Paths, _ => null),
            _store.Paths.ToolOutputDirectory);

        var result = await registry.RunAsync(
            new ToolCall("1", "write_file", Json(new { path = "a.txt", content = "x" })),
            new ToolContext(folder),
            Guid.NewGuid(),
            (_, _) => Task.FromResult<string?>(null),
            TestContext.Current.CancellationToken);

        Assert.False(result.Failed);
        using var connection = _store.Database.Open();
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM files"));
    }

    private async Task AnswerAsync(ListedModel model, Guid chat)
    {
        var tools = new[]
        {
            WriteFileTool.Create(Sandbox.ForTests(new SandboxSettings(), [], []), _store.Paths, _catalog),
            EditFileTool.Create(Sandbox.ForTests(new SandboxSettings(), [], []), _store.Paths, _catalog),
        };
        var runner = new TurnRunner(_store.Conversations, _store.Agent(model, tools), () => "test:default", _ => { });
        _runners.Add(runner);
        var turn = _store.Conversations.PostMessage(chat, "Write it.")!.TurnId;
        runner.Wake(chat);
        var events = await _store.UntilEndOfAsync(chat, turn);
        Assert.Equal(TurnStatuses.Completed, TemporaryStore.Data<TurnCompletedData>(events[^1]).Status);
    }

    private static string Json(object arguments) => JsonSerializer.Serialize(arguments);
}
