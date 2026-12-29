using System.Net;
using System.Text.Json;
using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;
using static Enkidu.Core.Tests.ListedModel;

namespace Enkidu.Core.Tests;

public sealed class ImageInputTests : IDisposable
{
    private readonly TemporaryStore _store = new();
    private readonly List<TurnRunner> _runners = [];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (var runner in _runners)
        {
            runner.StopAsync().GetAwaiter().GetResult();
        }

        _store.Dispose();
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void A_file_is_recognized_by_its_first_bytes(byte[] file, string? mediaType) =>
        Assert.Equal(mediaType, ImageRules.MediaTypeOf(file));

    public static TheoryData<byte[], string?> Files() => new()
    {
        { TestImages.Png, ImageRules.Png },
        { TestImages.Jpeg, ImageRules.Jpeg },
        { TestImages.Gif, ImageRules.Gif },
        { TestImages.Webp, ImageRules.Webp },
        { "GIF87a"u8.ToArray(), ImageRules.Gif },
        { "just words"u8.ToArray(), null },
        { [], null },
        // A RIFF file that is not WebP, and one that is cut off before it says what it holds.
        { [.. "RIFF"u8, 4, 0, 0, 0, .. "WAVE"u8], null },
        { [.. "RIFF"u8, 4, 0, 0, 0, .. "WEB"u8], null },
        { [.. "RIFF"u8, 4, 0, 0, 0, .. "WEBP"u8], ImageRules.Webp },
        { [0x89, 0x50, 0x4E, 0x47], null },
    };

    [Fact]
    public void Each_image_type_has_an_extension_and_anything_else_is_refused()
    {
        Assert.Equal(["png", "jpg", "gif", "webp"], ImageRules.MediaTypes.Select(ImageRules.ExtensionOf));
        Assert.Throws<ArgumentException>(() => ImageRules.ExtensionOf("image/svg+xml"));
    }

    [Fact]
    public async Task A_message_sent_with_images_lists_them_in_its_data_and_keeps_their_files()
    {
        var id = _store.Conversations.Create(spaceId: null).Id;
        var png = _store.Images.Save(id, ImageRules.Png, TestImages.Png);
        var jpeg = _store.Images.Save(id, ImageRules.Jpeg, TestImages.Jpeg);

        var posted = _store.Conversations.PostMessage(id, "look at these", [png, jpeg])!;

        // The shape that was approved for messages.data: the existing column, a list under "images".
        using var connection = _store.Database.Open();
        var data = connection.ExecuteScalar<string>("SELECT data FROM messages WHERE id = @MessageId", new { posted.MessageId });
        Assert.Equal(
            $$"""{"images":[{"id":"{{png.Id}}","mediaType":"image/png","bytes":{{TestImages.Png.Length}}},{"id":"{{jpeg.Id}}","mediaType":"image/jpeg","bytes":{{TestImages.Jpeg.Length}}}]}""",
            data);
        var message = Assert.Single(_store.Conversations.History(id, posted.TurnId));
        Assert.Equal(["image/png", "image/jpeg"], message.Images.Select(image => image.MediaType));
        Assert.Equal([TestImages.Png, TestImages.Jpeg], message.Images.Select(image => image.Read()));
        Assert.Equal([TestImages.Png.Length, TestImages.Jpeg.Length], message.Images.Select(image => image.Bytes));
        var stored = Assert.Single(_store.Library.Detail(id)!.Messages);
        Assert.Equal([png, jpeg], stored.Images);
        var created = TemporaryStore.Data<MessageData>(_store.Events.Read(id, after: 0)[0]);
        Assert.Equal([png, jpeg], created.Images);
        var tokens = await Task.FromResult(ContextCompactor.Estimate(null, [], null, [message]));
        Assert.True(tokens > 2_000, $"two images count for something: {tokens}");
    }

    [Fact]
    public void A_message_without_images_has_no_images_and_its_data_is_untouched()
    {
        var id = _store.Conversations.Create(spaceId: null).Id;

        var posted = _store.Conversations.PostMessage(id, "plain", [])!;

        using var connection = _store.Database.Open();
        Assert.Null(connection.ExecuteScalar<string?>("SELECT data FROM messages WHERE id = @MessageId", new { posted.MessageId }));
        Assert.Empty(Assert.Single(_store.Conversations.History(id, posted.TurnId)).Images);
        Assert.Null(Assert.Single(_store.Library.Detail(id)!.Messages).Images);
    }

    [Fact]
    public void An_image_is_found_only_in_the_conversation_it_was_sent_in()
    {
        var first = _store.Conversations.Create(spaceId: null).Id;
        var second = _store.Conversations.Create(spaceId: null).Id;
        var image = _store.Images.Save(first, ImageRules.Gif, TestImages.Gif);
        _store.Conversations.PostMessage(first, "", [image]);

        Assert.Equal(image, _store.Library.Image(first, image.Id));
        Assert.Null(_store.Library.Image(second, image.Id));
        Assert.Null(_store.Library.Image(first, Guid.NewGuid()));
    }

    [Fact]
    public void A_chat_that_began_with_only_an_image_is_listed_as_one()
    {
        var id = _store.Conversations.Create(spaceId: null).Id;
        _store.Conversations.PostMessage(id, "", [_store.Images.Save(id, ImageRules.Png, TestImages.Png)]);

        Assert.Equal("[image]", Assert.Single(_store.Library.List(ArchiveFilters.Exclude, query: null, limit: 10)).Preview);
    }

    [Fact]
    public void Deleting_a_conversation_deletes_its_images_and_only_its_own()
    {
        var gone = _store.Conversations.Create(spaceId: null).Id;
        var kept = _store.Conversations.Create(spaceId: null).Id;
        var goneImage = _store.Images.Save(gone, ImageRules.Png, TestImages.Png);
        var keptImage = _store.Images.Save(kept, ImageRules.Png, TestImages.Png);
        _store.Conversations.PostMessage(gone, "", [goneImage]);
        _store.Conversations.PostMessage(kept, "", [keptImage]);
        // Delete refuses a conversation that has a queued turn, so the turns are ended first.
        using (var connection = _store.Database.Open())
        {
            connection.Execute("UPDATE turns SET status = 'completed'");
        }

        Assert.Equal(DeleteOutcome.Deleted, _store.Library.Delete(gone));

        Assert.False(Directory.Exists(Path.Combine(_store.AttachmentsDirectory, gone.ToString())));
        Assert.Equal(TestImages.Png, _store.Images.Read(kept, keptImage));
    }

    [Fact]
    public void An_image_that_was_removed_cannot_be_opened_and_removing_twice_is_harmless()
    {
        var id = _store.Conversations.Create(spaceId: null).Id;
        var image = _store.Images.Save(id, ImageRules.Webp, TestImages.Webp);
        using (var open = _store.Images.Open(id, image))
        {
            Assert.NotNull(open);
        }

        _store.Images.Remove(id, [image]);
        Assert.Null(_store.Images.Open(id, image));
        _store.Images.Remove(id, [image]);
        _store.Images.RemoveAll(id);
        _store.Images.RemoveAll(id);

        Assert.Null(_store.Images.Open(id, image));
    }

    [Theory]
    [InlineData(null, 1, "look")]
    [InlineData(true, 1, "look")]
    [InlineData(false, 0, "look\n[image: image/png]")]
    public async Task A_model_that_cannot_see_images_is_told_of_each_in_words(bool? accepts, int images, string content)
    {
        _store.AcceptsImages = accepts is null ? null : (_, _) => Task.FromResult(accepts.Value);
        var model = new ListedModel(Says("A cat."));
        var runner = Runner(model);
        var id = _store.Conversations.Create(spaceId: null).Id;
        var turn = _store.Conversations.PostMessage(id, "look", [_store.Images.Save(id, ImageRules.Png, TestImages.Png)])!.TurnId;

        runner.Wake(id);
        await _store.UntilEndOfAsync(id, turn);

        var sent = Assert.Single(Assert.Single(model.Requests).Messages);
        Assert.Equal((content, images), (sent.Undated(), sent.Images.Count));
    }

    [Fact]
    public void A_message_of_only_images_becomes_only_their_markers()
    {
        var image = new ModelImage(ImageRules.Png, TestImages.Png.Length, () => TestImages.Png);

        var words = new ModelMessage(MessageRoles.User, "") { Images = [image, image] }.WithImagesAsText();

        Assert.Equal("[image: image/png]\n[image: image/png]", words.Undated());
    }

    [Fact]
    public async Task Images_sent_earlier_in_a_longer_chat_are_words_too_for_a_model_that_cannot_see_them()
    {
        _store.AcceptsImages = (_, _) => Task.FromResult(false);
        var model = new ListedModel(Says("A cat."), Says("Still a cat."), Says("Yes."));
        var runner = Runner(model);
        var id = _store.Conversations.Create(spaceId: null).Id;
        var first = _store.Conversations.PostMessage(id, "look", [_store.Images.Save(id, ImageRules.Png, TestImages.Png)])!.TurnId;
        runner.Wake(id);
        await _store.UntilEndOfAsync(id, first);
        var second = _store.Conversations.PostMessage(id, "again")!.TurnId;
        runner.Wake(id);
        await _store.UntilEndOfAsync(id, second);
        var third = _store.Conversations.PostMessage(id, "", [_store.Images.Save(id, ImageRules.Png, TestImages.Png)])!.TurnId;
        runner.Wake(id);
        await _store.UntilEndOfAsync(id, third);

        var requests = model.Requests.ToArray();
        var asked = requests[1].Messages;
        Assert.Equal(["look\n[image: image/png]", "A cat.", "again"], asked.Select(message => message.Undated()));
        Assert.All(requests[2].Messages, message => Assert.Empty(message.Images));
        Assert.Equal("[image: image/png]", requests[2].Messages[^1].Undated());
    }

    [Fact]
    public async Task What_a_model_was_not_given_stays_in_the_conversation_for_a_model_that_can_see_it()
    {
        _store.AcceptsImages = (model, _) => Task.FromResult(model == "test:vision");
        var blind = new ListedModel(Says("A cat."));
        var id = _store.Conversations.Create(spaceId: null).Id;
        var turn = _store.Conversations.PostMessage(id, "look", [_store.Images.Save(id, ImageRules.Png, TestImages.Png)])!.TurnId;
        var runner = Runner(blind);
        runner.Wake(id);
        await _store.UntilEndOfAsync(id, turn);

        var later = _store.Conversations.PostMessage(id, "again")!.TurnId;

        Assert.Single(Assert.Single(_store.Conversations.History(id, later), message => message.Content == "look").Images);
    }

    [Fact]
    public void An_export_names_each_image_where_it_was_sent()
    {
        var id = _store.Conversations.Create(spaceId: null).Id;
        _store.Conversations.PostMessage(id, "what is this", [_store.Images.Save(id, ImageRules.Png, TestImages.Png)]);
        _store.Conversations.PostMessage(id, "", [_store.Images.Save(id, ImageRules.Jpeg, TestImages.Jpeg)]);

        var markdown = ConversationExport.ToMarkdown(_store.Library.Detail(id)!);

        Assert.Contains("## You\n\nwhat is this\n\n[image: image/png]\n", markdown);
        Assert.Contains("## You\n\n[image: image/jpeg]\n", markdown);
    }

    [Fact]
    public async Task OpenRouter_is_sent_a_message_with_images_as_a_list_of_parts_and_other_messages_as_text()
    {
        var stub = new StubHttp().Streams("""{"choices":[{"delta":{"content":"ok"},"finish_reason":"stop"}]}""", "[DONE]");
        using var http = new HttpClient(stub);
        var model = new OpenAiCompatibleModel(http, ProviderTable.OpenRouter, new Uri("https://stub.test/api/v1"), () => "sk-test", "the-secrets-file", new SkippedWaits());
        var image = new ModelImage(ImageRules.Png, TestImages.Png.Length, () => TestImages.Png);
        var request = new ModelRequest(
            "vendor/name",
            "Be brief.",
            [
                new ModelMessage(MessageRoles.User, "what is this") { Images = [image] },
                new ModelMessage(MessageRoles.Assistant, "A cat."),
                new ModelMessage(MessageRoles.User, "") { Images = [image, image] },
            ],
            []);

        await foreach (var _ in model.ReplyAsync(request, Cancellation))
        {
        }

        var url = $"data:image/png;base64,{Convert.ToBase64String(TestImages.Png)}";
        var part = $$$"""{"type":"image_url","image_url":{"url":"{{{url}}}"}}""";
        using var sent = JsonDocument.Parse(Assert.Single(stub.Requests).Body);
        using var expected = JsonDocument.Parse(
            $$$"""
            [
              {"role":"system","content":"Be brief."},
              {"role":"user","content":[{"type":"text","text":"what is this"},{{{part}}}]},
              {"role":"assistant","content":"A cat."},
              {"role":"user","content":[{{{part}}},{{{part}}}]}
            ]
            """);
        Assert.True(JsonElement.DeepEquals(expected.RootElement, sent.RootElement.GetProperty("messages")), sent.RootElement.ToString());
    }

    [Fact]
    public async Task OpenRouters_list_says_which_models_take_images()
    {
        using var http = new HttpClient(new StubHttp().Answers(
            """
            {"data":[
              {"id":"v/sees","architecture":{"input_modalities":["text","image"]},"supported_parameters":["tools"]},
              {"id":"v/reads","architecture":{"input_modalities":["text"]},"supported_parameters":["tools"]},
              {"id":"v/unsaid","supported_parameters":["tools"]},
              {"id":"v/odd","architecture":{"input_modalities":"image"},"supported_parameters":["tools"]}
            ]}
            """));

        var entries = await new OpenRouterCatalog(http, new Uri("https://stub.test/api/v1")).FetchAsync(Cancellation);

        Assert.Equal([true, false, false, false], entries.Select(entry => entry.Info.AcceptsImages));
    }

    private TurnRunner Runner(IChatModel model, params Tool[] tools)
    {
        var runner = new TurnRunner(_store.Conversations, _store.Agent(model, tools), () => "test:default", _ => { });
        _runners.Add(runner);
        return runner;
    }
}
