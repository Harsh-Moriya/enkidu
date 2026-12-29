using System.Text.Json;
using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;
using static Enkidu.Core.Tests.ListedModel;

namespace Enkidu.Core.Tests;

public sealed class ImageToolResultTests : IDisposable
{
    private readonly TemporaryStore _store = new();
    private readonly TemporaryHome _home = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("enkidu-work-").FullName;
    private readonly List<TurnRunner> _runners = [];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private ToolRegistry Registry => new(
        [ReadFileTool.Create(Sandbox.ForTests(new SandboxSettings(), [], []), _home.Paths.ToolOutputDirectory, _home.Paths.ConfigDirectory)],
        new Secrets(_home.Paths, _ => null),
        _home.Paths.ToolOutputDirectory);

    public void Dispose()
    {
        foreach (var runner in _runners)
        {
            runner.StopAsync().GetAwaiter().GetResult();
        }

        _store.Dispose();
        _home.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Theory]
    [InlineData("pic.png", ImageRules.Png)]
    [InlineData("pic.jpg", ImageRules.Jpeg)]
    [InlineData("pic.gif", ImageRules.Gif)]
    [InlineData("pic.webp", ImageRules.Webp)]
    public async Task An_image_file_is_returned_as_an_image_to_a_model_that_can_see_it(string name, string mediaType)
    {
        var bytes = mediaType switch
        {
            ImageRules.Png => TestImages.Png,
            ImageRules.Jpeg => TestImages.Jpeg,
            ImageRules.Gif => TestImages.Gif,
            _ => TestImages.Webp,
        };
        await File.WriteAllBytesAsync(Path.Combine(_folder, name), bytes, Cancellation);

        var result = await ReadAsync($$"""{"path":"{{name}}"}""", acceptsImages: true);

        Assert.False(result.Failed);
        Assert.Equal($"{Path.Combine(_folder, name)} is an image ({mediaType}, {bytes.Length} bytes), shown to you with this result.", result.Output);
        var image = Assert.Single(result.Images!);
        Assert.Equal(mediaType, image.MediaType);
        Assert.Equal(bytes, image.Data);
    }

    [Fact]
    public async Task An_image_is_recognized_by_its_bytes_and_not_by_its_name()
    {
        await File.WriteAllBytesAsync(Path.Combine(_folder, "notes.txt"), TestImages.Png, Cancellation);
        await File.WriteAllTextAsync(Path.Combine(_folder, "pic.png"), "just words", Cancellation);

        var disguised = await ReadAsync("""{"path":"notes.txt"}""", acceptsImages: true);
        var text = await ReadAsync("""{"path":"pic.png"}""", acceptsImages: true);

        Assert.Equal(ImageRules.Png, Assert.Single(disguised.Images!).MediaType);
        Assert.Equal(("just words", null), (text.Output, text.Images));
    }

    [Fact]
    public async Task A_model_that_cannot_see_images_is_told_so_and_given_none()
    {
        await File.WriteAllBytesAsync(Path.Combine(_folder, "pic.png"), TestImages.Png, Cancellation);

        var result = await ReadAsync("""{"path":"pic.png"}""", acceptsImages: false);

        Assert.True(result.Failed);
        Assert.Contains($"{Path.Combine(_folder, "pic.png")} is an image, and the model answering cannot be shown images", result.Output);
        Assert.Null(result.Images);
    }

    [Fact]
    public async Task An_image_over_the_size_limit_is_not_shown_and_one_at_the_limit_is()
    {
        var over = new byte[ImageRules.MostBytes + 1];
        TestImages.Png.CopyTo(over, 0);
        var atLimit = new byte[ImageRules.MostBytes];
        TestImages.Png.CopyTo(atLimit, 0);
        await File.WriteAllBytesAsync(Path.Combine(_folder, "over.png"), over, Cancellation);
        await File.WriteAllBytesAsync(Path.Combine(_folder, "at.png"), atLimit, Cancellation);

        var refused = await ReadAsync("""{"path":"over.png"}""", acceptsImages: true);
        var shown = await ReadAsync("""{"path":"at.png"}""", acceptsImages: true);

        Assert.Equal(($"{Path.Combine(_folder, "over.png")} is an image larger than 5 MB, too large to show.", true, null), (refused.Output, refused.Failed, refused.Images));
        Assert.Single(shown.Images!);
    }

    [Fact]
    public async Task A_picture_the_model_asked_for_is_stored_with_its_result_and_seen_in_the_next_request()
    {
        await File.WriteAllBytesAsync(Path.Combine(_folder, "pic.png"), TestImages.Png, Cancellation);
        var model = new ListedModel(
            [Calls("call-1", "read_file", """{"path":"pic.png"}"""), new ReplyEnd("tool_calls", null)],
            Says("A cat."),
            Says("Still a cat."));
        var runner = Runner(model);
        var id = _store.Conversations.Create(spaceId: null, _folder).Id;

        var turn = await AnswerAsync(runner, id, "look at pic.png");
        await AnswerAsync(runner, id, "again");

        var requests = model.Requests.ToArray();
        var seen = requests[1].Messages.Single(message => message.Role == MessageRoles.Tool);
        Assert.Equal([TestImages.Png], seen.Images.Select(image => image.Read()));
        var completed = TemporaryStore.Data<ToolCompletedData>(_store.Events.Read(id, after: 0).Single(entry => entry.Type == EventTypes.ToolCompleted));
        var stored = Assert.Single(completed.Images!);
        Assert.Equal((ImageRules.Png, TestImages.Png.Length), (stored.MediaType, stored.Bytes));
        Assert.Equal(TestImages.Png, _store.Images.Read(id, stored));
        var detail = _store.Library.Detail(id)!;
        Assert.Equal(stored, Assert.Single(detail.Messages.Single(message => message.Role == MessageRoles.Tool).Images!));
        Assert.Equal(stored, _store.Library.Image(id, stored.Id));
        Assert.Equal([TestImages.Png], requests[2].Messages.Single(message => message.Role == MessageRoles.Tool).Images.Select(image => image.Read()));
        Assert.NotEqual(Guid.Empty, turn);
    }

    [Fact]
    public async Task A_model_that_cannot_see_images_is_not_shown_the_file_and_the_chat_keeps_no_picture()
    {
        _store.AcceptsImages = (_, _) => Task.FromResult(false);
        await File.WriteAllBytesAsync(Path.Combine(_folder, "pic.png"), TestImages.Png, Cancellation);
        var model = new ListedModel(
            [Calls("call-1", "read_file", """{"path":"pic.png"}"""), new ReplyEnd("tool_calls", null)],
            Says("I cannot see it."));
        var runner = Runner(model);
        var id = _store.Conversations.Create(spaceId: null, _folder).Id;

        await AnswerAsync(runner, id, "look at pic.png");

        var tool = model.Requests.ToArray()[1].Messages.Single(message => message.Role == MessageRoles.Tool);
        Assert.Empty(tool.Images);
        Assert.Contains("the model answering cannot be shown images", tool.Content);
        Assert.Empty(Directory.Exists(_store.AttachmentsDirectory) ? Directory.GetFiles(_store.AttachmentsDirectory, "*", SearchOption.AllDirectories) : []);
    }

    [Fact]
    public async Task A_chat_that_moves_to_a_model_without_sight_gets_a_marker_in_place_of_the_picture_a_tool_returned()
    {
        await File.WriteAllBytesAsync(Path.Combine(_folder, "pic.png"), TestImages.Png, Cancellation);
        var seeing = new ListedModel([Calls("call-1", "read_file", """{"path":"pic.png"}"""), new ReplyEnd("tool_calls", null)], Says("A cat."));
        var id = _store.Conversations.Create(spaceId: null, _folder).Id;
        await AnswerAsync(Runner(seeing), id, "look at pic.png");
        _store.AcceptsImages = (_, _) => Task.FromResult(false);
        var blind = new ListedModel(Says("Yes."));

        await AnswerAsync(Runner(blind), id, "still there?");

        var tool = blind.Requests.Single().Messages.Single(message => message.Role == MessageRoles.Tool);
        Assert.Empty(tool.Images);
        Assert.EndsWith("\n[image: image/png]", tool.Content);
    }

    [Fact]
    public void A_tool_result_without_pictures_keeps_the_data_it_always_had()
    {
        var id = _store.Conversations.Create(spaceId: null).Id;
        var turn = _store.Conversations.PostMessage(id, "hi")!.TurnId;
        var message = Guid.NewGuid();

        _store.Conversations.CompleteTool(id, new ToolCompletedData(message, turn, "call-1", "read_file", false, "words"), []);

        using var connection = _store.Database.Open();
        Assert.Equal(
            """{"callId":"call-1","tool":"read_file","failed":false}""",
            connection.ExecuteScalar<string>("SELECT data FROM messages WHERE id = @message", new { message }));
    }

    [Fact]
    public void Pictures_whose_result_could_not_be_stored_are_not_left_behind()
    {
        var id = _store.Conversations.Create(spaceId: null).Id;
        var result = new ToolCompletedData(Guid.NewGuid(), _store.Conversations.PostMessage(id, "hi")!.TurnId, "call-1", "read_file", false, "words");
        _store.Conversations.CompleteTool(id, result, [new ToolImage(ImageRules.Png, TestImages.Png)]);
        var kept = Directory.GetFiles(_store.AttachmentsDirectory, "*", SearchOption.AllDirectories);

        // The same message id cannot be stored twice.
        Assert.ThrowsAny<Exception>(() => _store.Conversations.CompleteTool(id, result, [new ToolImage(ImageRules.Jpeg, TestImages.Jpeg)]));

        Assert.Equal(kept, Directory.GetFiles(_store.AttachmentsDirectory, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Deleting_the_conversation_deletes_the_pictures_its_tools_returned()
    {
        await File.WriteAllBytesAsync(Path.Combine(_folder, "pic.png"), TestImages.Png, Cancellation);
        var model = new ListedModel([Calls("call-1", "read_file", """{"path":"pic.png"}"""), new ReplyEnd("tool_calls", null)], Says("A cat."));
        var id = _store.Conversations.Create(spaceId: null, _folder).Id;
        await AnswerAsync(Runner(model), id, "look at pic.png");
        Assert.NotEmpty(Directory.GetFiles(_store.AttachmentsDirectory, "*", SearchOption.AllDirectories));

        Assert.Equal(DeleteOutcome.Deleted, _store.Library.Delete(id));

        Assert.Empty(Directory.Exists(_store.AttachmentsDirectory) ? Directory.GetFiles(_store.AttachmentsDirectory, "*", SearchOption.AllDirectories) : []);
    }

    [Fact]
    public async Task A_tool_picture_is_counted_in_a_summarys_size_named_in_an_export_and_left_out_of_the_summarized_text()
    {
        await File.WriteAllBytesAsync(Path.Combine(_folder, "pic.png"), TestImages.Png, Cancellation);
        var model = new ListedModel([Calls("call-1", "read_file", """{"path":"pic.png"}"""), new ReplyEnd("tool_calls", null)], Says("A cat."));
        var id = _store.Conversations.Create(spaceId: null, _folder).Id;
        var turn = await AnswerAsync(Runner(model), id, "look at pic.png");

        var markdown = ConversationExport.ToMarkdown(_store.Library.Detail(id)!);
        var withImage = _store.Conversations.History(id, turn).Single(message => message.Role == MessageRoles.Tool);

        Assert.Contains("### Tool result: read_file\n\n```\n", markdown.ReplaceLineEndings("\n"));
        Assert.Contains("shown to you with this result.\n[image: image/png]\n```", markdown.ReplaceLineEndings("\n"));
        Assert.Single(withImage.Images);
        Assert.True(
            ContextCompactor.Estimate(null, [], null, [withImage]) > ContextCompactor.Estimate(null, [], null, [withImage with { Images = [] }]));
    }

    [Fact]
    public async Task OpenRouter_is_sent_what_tools_returned_as_one_user_message_after_the_tool_messages()
    {
        var stub = new StubHttp().Streams("""{"choices":[{"delta":{"content":"ok"},"finish_reason":"stop"}]}""", "[DONE]");
        using var http = new HttpClient(stub);
        var model = new OpenAiCompatibleModel(http, ProviderTable.OpenRouter, new Uri("https://stub.test/api/v1"), () => "sk-test", "the-secrets-file", new SkippedWaits());
        var png = new ModelImage(ImageRules.Png, TestImages.Png.Length, () => TestImages.Png);
        var jpeg = new ModelImage(ImageRules.Jpeg, TestImages.Jpeg.Length, () => TestImages.Jpeg);
        var request = new ModelRequest(
            "vendor/name",
            null,
            [
                new ModelMessage(MessageRoles.User, "look"),
                new ModelMessage(MessageRoles.Assistant, "") { ToolCalls = [new ToolCall("a", "read_file", "{}"), new ToolCall("b", "read_file", "{}"), new ToolCall("c", "read_file", "{}")] },
                new ModelMessage(MessageRoles.Tool, "first") { ToolCallId = "a", Images = [png] },
                new ModelMessage(MessageRoles.Tool, "second") { ToolCallId = "b" },
                new ModelMessage(MessageRoles.Tool, "third") { ToolCallId = "c", Images = [jpeg] },
                new ModelMessage(MessageRoles.Assistant, "Two pictures."),
                new ModelMessage(MessageRoles.User, "and now"),
            ],
            []);

        await foreach (var _ in model.ReplyAsync(request, Cancellation))
        {
        }

        string Part(byte[] file, string type) => $$$"""{"type":"image_url","image_url":{"url":"data:{{{type}}};base64,{{{Convert.ToBase64String(file)}}}"}}""";
        using var sent = JsonDocument.Parse(Assert.Single(stub.Requests).Body);
        using var expected = JsonDocument.Parse(
            $$$"""
            [
              {"role":"user","content":"look"},
              {"role":"assistant","content":"","tool_calls":[
                {"id":"a","type":"function","function":{"name":"read_file","arguments":"{}"}},
                {"id":"b","type":"function","function":{"name":"read_file","arguments":"{}"}},
                {"id":"c","type":"function","function":{"name":"read_file","arguments":"{}"}}]},
              {"role":"tool","content":"first","tool_call_id":"a"},
              {"role":"tool","content":"second","tool_call_id":"b"},
              {"role":"tool","content":"third","tool_call_id":"c"},
              {"role":"user","content":[{"type":"text","text":"The images returned by the tool calls above, in order."},{{{Part(TestImages.Png, ImageRules.Png)}}},{{{Part(TestImages.Jpeg, ImageRules.Jpeg)}}}]},
              {"role":"assistant","content":"Two pictures."},
              {"role":"user","content":"and now"}
            ]
            """);
        Assert.True(JsonElement.DeepEquals(expected.RootElement, sent.RootElement.GetProperty("messages")), sent.RootElement.ToString());
    }

    [Fact]
    public async Task Tool_pictures_at_the_end_of_a_request_are_sent_too()
    {
        var stub = new StubHttp().Streams("""{"choices":[{"delta":{"content":"ok"},"finish_reason":"stop"}]}""", "[DONE]");
        using var http = new HttpClient(stub);
        var model = new OpenAiCompatibleModel(http, ProviderTable.OpenRouter, new Uri("https://stub.test/api/v1"), () => "sk-test", "the-secrets-file", new SkippedWaits());
        var png = new ModelImage(ImageRules.Png, TestImages.Png.Length, () => TestImages.Png);
        var request = new ModelRequest(
            "vendor/name",
            null,
            [
                new ModelMessage(MessageRoles.Assistant, "") { ToolCalls = [new ToolCall("a", "read_file", "{}")] },
                new ModelMessage(MessageRoles.Tool, "first") { ToolCallId = "a", Images = [png] },
            ],
            []);

        await foreach (var _ in model.ReplyAsync(request, Cancellation))
        {
        }

        using var sent = JsonDocument.Parse(Assert.Single(stub.Requests).Body);
        var messages = sent.RootElement.GetProperty("messages");
        Assert.Equal(["assistant", "tool", "user"], messages.EnumerateArray().Select(message => message.GetProperty("role").GetString()));
        Assert.Equal(2, messages[2].GetProperty("content").GetArrayLength());
    }

    private Task<ToolResult> ReadAsync(string arguments, bool acceptsImages) =>
        Registry.RunAsync(
            new ToolCall("call-1", "read_file", arguments),
            new ToolContext(_folder, acceptsImages),
            Guid.NewGuid(),
            (_, _) => Task.FromResult<string?>(null),
            Cancellation);

    private async Task<Guid> AnswerAsync(TurnRunner runner, Guid conversationId, string message)
    {
        var turn = _store.Conversations.PostMessage(conversationId, message)!.TurnId;
        runner.Wake(conversationId);
        var events = await _store.UntilEndOfAsync(conversationId, turn);
        Assert.Equal(TurnStatuses.Completed, TemporaryStore.Data<TurnCompletedData>(events[^1]).Status);
        return turn;
    }

    private TurnRunner Runner(IChatModel model)
    {
        var runner = new TurnRunner(
            _store.Conversations, _store.Agent(model, ReadFileTool.Create(Sandbox.ForTests(new SandboxSettings(), [], []), _store.ToolOutputDirectory, _folder + "-secrets")), () => "test:default", _ => { });
        _runners.Add(runner);
        return runner;
    }
}
