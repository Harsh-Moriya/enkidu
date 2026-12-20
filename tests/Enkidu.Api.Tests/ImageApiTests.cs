using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class ImageApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();
    private readonly ScriptedModel _model = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync() => await _host.StartAsync(_model, catalog: CatalogModels.WithVision());

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task A_message_with_images_is_stored_given_to_the_model_and_its_images_can_be_fetched_again()
    {
        _model.Answer("what are these", "A cat and a dog.");
        var chat = await VisionChatAsync();

        using var posted = await SendAsync(chat, "what are these", TestImages.Input(TestImages.Png), TestImages.Input(TestImages.Jpeg));
        await UntilIdleAsync(chat);

        Assert.Equal(HttpStatusCode.Accepted, posted.StatusCode);
        var detail = (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(chat), Cancellation))!;
        var asked = detail.Messages[0];
        Assert.Equal(["image/png", "image/jpeg"], asked.Images!.Select(image => image.MediaType));
        Assert.Equal([TestImages.Png.Length, TestImages.Jpeg.Length], asked.Images!.Select(image => image.Bytes));
        Assert.Null(detail.Messages[1].Images);
        var fetched = new List<byte[]>();
        foreach (var image in asked.Images!)
        {
            using var response = await _host.Client.GetAsync(ApiV1.Image(chat, image.Id), Cancellation);
            Assert.Equal(image.MediaType, response.Content.Headers.ContentType?.MediaType);
            fetched.Add(await response.Content.ReadAsByteArrayAsync(Cancellation));
        }

        Assert.Equal([TestImages.Png, TestImages.Jpeg], fetched);
        var given = Assert.Single(_model.Requests).Messages[0];
        Assert.Equal([TestImages.Png, TestImages.Jpeg], given.Images.Select(image => image.Read()));
        Assert.Equal(["image/jpeg", "image/png"], TemporaryImageTypes(chat));
    }

    [Fact]
    public async Task A_message_may_be_only_images()
    {
        _model.Answer("", "A cat.");
        var chat = await VisionChatAsync();

        using var posted = await SendAsync(chat, "", TestImages.Input(TestImages.Webp));
        await UntilIdleAsync(chat);

        Assert.Equal(HttpStatusCode.Accepted, posted.StatusCode);
        Assert.Equal("A cat.", (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(chat), Cancellation))!.Messages[1].Content);
    }

    [Fact]
    public async Task A_model_that_takes_no_images_refuses_them_and_nothing_is_kept()
    {
        var chat = await _host.CreateConversationAsync();

        using var posted = await SendAsync(chat, "look", TestImages.Input(TestImages.Png));

        await AssertInvalidAsync(posted, "does not accept images");
        Assert.Empty((await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(chat), Cancellation))!.Messages);
        Assert.Empty(AttachmentFiles());
    }

    [Fact]
    public async Task Images_are_sent_on_when_the_models_list_cannot_be_had()
    {
        var unreachable = new ModelCatalog(
            new Dictionary<string, Func<CancellationToken, Task<IReadOnlyList<CatalogEntry>>>>
            {
                ["openrouter"] = _ => throw new HttpRequestException("offline"),
            },
            _ => true,
            TimeProvider.System,
            (_, _) => { });
        await _host.StartAsync(_model, catalog: unreachable);
        _model.Answer("look", "A cat.");
        var chat = await _host.CreateConversationAsync();

        using var posted = await SendAsync(chat, "look", TestImages.Input(TestImages.Png));
        await UntilIdleAsync(chat);

        Assert.Equal(HttpStatusCode.Accepted, posted.StatusCode);
    }

    [Theory]
    [InlineData("!!! not base64", "image/png", "must be the base64")]
    [InlineData("", "image/png", "must be the base64")]
    [InlineData("aGVsbG8gd29ybGQ=", "image/png", "is not a PNG, JPEG, GIF or WebP file")]
    public async Task A_file_that_is_not_an_image_is_refused(string data, string mediaType, string reason)
    {
        var chat = await VisionChatAsync();

        using var posted = await SendRawAsync(chat, "look", new ImageInput(mediaType, data));

        await AssertInvalidAsync(posted, reason);
        await AssertNothingKeptAsync(chat);
    }

    [Fact]
    public async Task An_image_is_refused_when_its_bytes_say_it_is_another_type_than_declared()
    {
        var chat = await VisionChatAsync();

        using var posted = await SendRawAsync(chat, "look", TestImages.Input(TestImages.Png, ImageRules.Jpeg));

        await AssertInvalidAsync(posted, "declared as image/jpeg but is image/png");
        await AssertNothingKeptAsync(chat);
    }

    [Fact]
    public async Task More_images_than_a_message_may_carry_are_refused()
    {
        var chat = await VisionChatAsync();
        var images = Enumerable.Repeat(TestImages.Input(TestImages.Png), ImageRules.MostPerMessage + 1).ToArray();

        using var posted = await SendRawAsync(chat, "look", images);

        await AssertInvalidAsync(posted, $"at most {ImageRules.MostPerMessage} images");
        await AssertNothingKeptAsync(chat);
    }

    [Fact]
    public async Task Exactly_as_many_images_as_a_message_may_carry_are_accepted()
    {
        _model.Answer("look", "Eight.");
        var chat = await VisionChatAsync();
        var images = Enumerable.Repeat(TestImages.Input(TestImages.Png), ImageRules.MostPerMessage).ToArray();

        using var posted = await SendRawAsync(chat, "look", images);
        await UntilIdleAsync(chat);

        Assert.Equal(HttpStatusCode.Accepted, posted.StatusCode);
        Assert.Equal(ImageRules.MostPerMessage, (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(chat), Cancellation))!.Messages[0].Images!.Count);
    }

    [Fact]
    public async Task A_refused_image_is_named_by_its_place_in_the_message()
    {
        var chat = await VisionChatAsync();

        using var posted = await SendRawAsync(chat, "look", TestImages.Input(TestImages.Png), new ImageInput(ImageRules.Png, "aGVsbG8gd29ybGQ="));

        await AssertInvalidAsync(posted, "Image 2 is not a PNG");
        await AssertNothingKeptAsync(chat);
    }

    [Fact]
    public async Task An_image_without_data_is_refused()
    {
        var chat = await VisionChatAsync();
        using var body = new StringContent("""{"content":"look","images":[{"mediaType":"image/png"}]}""", System.Text.Encoding.UTF8, "application/json");

        using var posted = await _host.Client.PostAsync(ApiV1.Messages(chat), body, Cancellation);

        await AssertInvalidAsync(posted, "Image 1 must have data");
        await AssertNothingKeptAsync(chat);
    }

    [Fact]
    public async Task An_image_over_the_size_limit_is_refused_and_one_at_the_limit_is_not()
    {
        _model.Answer("look", "Big.");
        var chat = await VisionChatAsync();
        var over = new byte[ImageRules.MostBytes + 1];
        TestImages.Png.CopyTo(over, 0);
        var atLimit = new byte[ImageRules.MostBytes];
        TestImages.Png.CopyTo(atLimit, 0);

        using var refused = await SendRawAsync(chat, "look", TestImages.Input(over));
        await AssertInvalidAsync(refused, "larger than 5 MB");
        await AssertNothingKeptAsync(chat);
        using var accepted = await SendRawAsync(chat, "look", TestImages.Input(atLimit));
        await UntilIdleAsync(chat);

        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
    }

    [Fact]
    public async Task Images_for_a_conversation_that_does_not_exist_are_not_kept()
    {
        using var posted = await SendAsync(Guid.NewGuid(), "look", TestImages.Input(TestImages.Png));

        Assert.Equal(HttpStatusCode.NotFound, posted.StatusCode);
        Assert.Empty(AttachmentFiles());
    }

    [Fact]
    public async Task A_message_still_needs_words_or_an_image()
    {
        var chat = await VisionChatAsync();

        using var posted = await SendRawAsync(chat, "  ");

        await AssertInvalidAsync(posted, "content must not be empty");
    }

    [Fact]
    public async Task An_image_that_was_never_sent_is_not_found_and_neither_is_one_sent_in_another_chat()
    {
        _model.Answer("look", "A cat.");
        var chat = await VisionChatAsync();
        var other = await _host.CreateConversationAsync();
        using var posted = await SendAsync(chat, "look", TestImages.Input(TestImages.Png));
        await UntilIdleAsync(chat);
        var image = (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(chat), Cancellation))!.Messages[0].Images![0];

        using var unknown = await _host.Client.GetAsync(ApiV1.Image(chat, Guid.NewGuid()), Cancellation);
        using var elsewhere = await _host.Client.GetAsync(ApiV1.Image(other, image.Id), Cancellation);

        foreach (var response in new[] { unknown, elsewhere })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(ErrorCodes.ImageNotFound, (await response.Content.ReadFromJsonAsync<JsonElement>(Cancellation)).GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task Deleting_the_conversation_deletes_its_images()
    {
        _model.Answer("look", "A cat.");
        var chat = await VisionChatAsync();
        using var posted = await SendAsync(chat, "look", TestImages.Input(TestImages.Png));
        await UntilIdleAsync(chat);
        var image = (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(chat), Cancellation))!.Messages[0].Images![0];

        using var deleted = await _host.Client.DeleteAsync(ApiV1.Conversation(chat), Cancellation);
        using var fetched = await _host.Client.GetAsync(ApiV1.Image(chat, image.Id), Cancellation);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, fetched.StatusCode);
        Assert.Empty(AttachmentFiles());
    }

    private async Task<Guid> VisionChatAsync()
    {
        var chat = await _host.CreateConversationAsync();
        using var changed = await _host.Client.PatchAsJsonAsync(
            ApiV1.Conversation(chat), new UpdateConversationRequest(Model: CatalogModels.Vision), Cancellation);
        changed.EnsureSuccessStatusCode();
        return chat;
    }

    private Task<HttpResponseMessage> SendAsync(Guid chat, string content, params ImageInput[] images) => SendRawAsync(chat, content, images);

    private Task<HttpResponseMessage> SendRawAsync(Guid chat, string content, params ImageInput[] images) =>
        _host.Client.PostAsJsonAsync(ApiV1.Messages(chat), new PostMessageRequest(content, images), Cancellation);

    private async Task UntilIdleAsync(Guid chat)
    {
        while ((await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(chat), Cancellation))!.Active is not null)
        {
            await Task.Delay(20, Cancellation);
        }
    }

    private async Task AssertNothingKeptAsync(Guid chat)
    {
        Assert.Empty((await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(chat), Cancellation))!.Messages);
        Assert.Empty(AttachmentFiles());
    }

    private static async Task AssertInvalidAsync(HttpResponseMessage response, string reason)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Cancellation);
        Assert.Equal(ErrorCodes.InvalidRequest, problem.GetProperty("code").GetString());
        Assert.Contains(reason, problem.GetProperty("detail").GetString());
    }

    private string[] AttachmentFiles() =>
        Directory.Exists(_host.Paths.AttachmentsDirectory)
            ? Directory.GetFiles(_host.Paths.AttachmentsDirectory, "*", SearchOption.AllDirectories)
            : [];

    // By type, not by file name: the names are version 7 ids, which are in the order they were made only when made in different
    // milliseconds.
    private string[] TemporaryImageTypes(Guid chat) => [.. Directory
        .GetFiles(Path.Combine(_host.Paths.AttachmentsDirectory, chat.ToString()))
        .Select(file => Path.GetExtension(file) == ".png" ? ImageRules.Png : ImageRules.Jpeg)
        .Order(StringComparer.Ordinal)];
}
