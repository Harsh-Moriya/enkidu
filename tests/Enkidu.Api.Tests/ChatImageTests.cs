using System.Net.Http.Json;
using Enkidu.Cli;
using Enkidu.Contracts;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class ChatImageTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();
    private readonly ScriptedModel _model = new();
    private readonly StringWriter _screen = new();
    private readonly CancellationTokenSource _deadline =
        CancellationTokenSource.CreateLinkedTokenSource(ApiTestHost.Cancellation);

    public async ValueTask InitializeAsync()
    {
        _deadline.CancelAfter(TimeSpan.FromSeconds(30));
        await _host.StartAsync(_model, catalog: CatalogModels.WithVision());
        Directory.CreateDirectory(_host.Paths.Home);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        _deadline.Dispose();
        _screen.Dispose();
    }

    [Fact]
    public async Task An_attached_image_goes_with_the_next_message_only()
    {
        File.WriteAllBytes(Path.Combine(_host.Paths.Home, "cat.png"), TestImages.Png);
        _model.Answer("what is this", "A cat.");
        _model.Answer("and now", "Nothing.");

        await ChatAsync("/image cat.png\nwhat is this\nand now\n", new ChatChoice(CatalogModels.Vision, null));

        Assert.Contains("(Attached cat.png. 1 of 8 will go with your next message.)", _screen.ToString());
        var asked = _model.Requests.ToArray();
        var image = Assert.Single(asked[0].Messages[0].Images);
        Assert.Equal(ImageRules.Png, image.MediaType);
        Assert.Equal(TestImages.Png, image.Read());
        Assert.Empty(asked[1].Messages[^1].Images);
    }

    [Fact]
    public async Task An_empty_line_sends_the_attached_images_alone_and_without_images_it_sends_nothing()
    {
        File.WriteAllBytes(Path.Combine(_host.Paths.Home, "cat.png"), TestImages.Png);
        _model.Answer("", "A cat.");

        await ChatAsync("\n/image cat.png\n\n\n", new ChatChoice(CatalogModels.Vision, null));

        var asked = Assert.Single(_model.Requests);
        Assert.Equal("", asked.Messages[^1].Undated());
        Assert.Single(asked.Messages[^1].Images);
    }

    [Fact]
    public async Task Attached_images_are_listed_and_can_be_dropped_before_they_are_sent()
    {
        File.WriteAllBytes(Path.Combine(_host.Paths.Home, "a.png"), TestImages.Png);
        File.WriteAllBytes(Path.Combine(_host.Paths.Home, "b.gif"), TestImages.Gif);
        _model.Answer("hello", "Hi.");

        await ChatAsync("/image\n/image a.png\n/image \"b.gif\"\n/image\n/image clear\n/image\nhello\n", new ChatChoice(CatalogModels.Vision, null));

        var text = _screen.ToString();
        Assert.Contains("(No images are attached. /image <path> attaches one to your next message.)", text);
        Assert.Contains("(Attached b.gif. 2 of 8 will go with your next message.)", text);
        Assert.Contains("(Attached to your next message: a.png, b.gif.)", text);
        Assert.Contains("(No images are attached.)", text);
        Assert.Empty(Assert.Single(_model.Requests).Messages[0].Images);
    }

    [Fact]
    public async Task A_file_that_cannot_be_sent_is_said_so_and_nothing_is_attached()
    {
        File.WriteAllText(Path.Combine(_host.Paths.Home, "notes.txt"), "just words");
        var big = new byte[ImageRules.MostBytes + 1];
        TestImages.Png.CopyTo(big, 0);
        File.WriteAllBytes(Path.Combine(_host.Paths.Home, "big.png"), big);
        _model.Answer("hello", "Hi.");

        await ChatAsync("/image gone.png\n/image notes.txt\n/image big.png\n/image\nhello\n", new ChatChoice(CatalogModels.Vision, null));

        var text = _screen.ToString();
        Assert.Contains($"(There is no file {Path.Combine(_host.Paths.Home, "gone.png")}.)", text);
        Assert.Contains("(notes.txt is not a PNG, JPEG, GIF or WebP file.)", text);
        Assert.Contains("(big.png is larger than 5 MB.)", text);
        Assert.Contains("(No images are attached.", text);
        Assert.Empty(Assert.Single(_model.Requests).Messages[0].Images);
    }

    [Fact]
    public async Task No_more_images_than_a_message_may_carry_can_be_attached()
    {
        File.WriteAllBytes(Path.Combine(_host.Paths.Home, "a.png"), TestImages.Png);
        var typed = string.Concat(Enumerable.Repeat("/image a.png\n", ImageRules.MostPerMessage + 1));

        await ChatAsync(typed);

        Assert.Contains($"(A message may carry at most {ImageRules.MostPerMessage} images.)", _screen.ToString());
        Assert.Contains($"{ImageRules.MostPerMessage} of {ImageRules.MostPerMessage} will go", _screen.ToString());
    }

    [Fact]
    public async Task A_model_that_takes_no_images_leaves_the_message_unsent_and_the_images_attached_for_another_model()
    {
        File.WriteAllBytes(Path.Combine(_host.Paths.Home, "cat.png"), TestImages.Png);
        _model.Answer("what is this", "A cat.");

        await ChatAsync($"/image cat.png\nwhat is this\n/model {CatalogModels.Vision}\nwhat is this\n");

        Assert.Contains($"does not accept images. GET {ApiV1.Models} shows which models do. Your message was not sent.)", _screen.ToString());
        var request = Assert.Single(_model.Requests);
        Assert.Equal((CatalogModels.Vision, 1), (request.Model, request.Messages[0].Images.Count));
    }

    [Fact]
    public async Task A_chat_that_is_resumed_shows_where_images_were_sent()
    {
        File.WriteAllBytes(Path.Combine(_host.Paths.Home, "cat.png"), TestImages.Png);
        _model.Answer("what is this", "A cat.");
        await ChatAsync("/image cat.png\nwhat is this\n", new ChatChoice(CatalogModels.Vision, null));
        var chat = (await _host.Client.GetFromJsonAsync<ConversationList>(ApiV1.Conversations, ApiTestHost.Cancellation))!.Items[0].Id;
        _screen.GetStringBuilder().Clear();

        await ChatAsync("", resume: chat);

        Assert.Contains("> what is this\n[image: image/png]\nA cat.", _screen.ToString().ReplaceLineEndings("\n"));
    }

    [Fact]
    public void A_model_that_takes_images_is_marked_in_the_list()
    {
        var reads = new ModelInfo("p:reads", "p", "Reads", null, null, null, new ReasoningSupport(false, [], null), Available: true);

        var lines = ModelListing.Lines([reads, reads with { Id = "p:sees", AcceptsImages = true }], defaultModel: "none").ToArray();

        Assert.DoesNotContain("[images]", lines[0]);
        Assert.EndsWith("  [images]", lines[1]);
    }

    private async Task ChatAsync(string typed, ChatChoice? choice = null, Guid? resume = null)
    {
        var screen = new ChatScreen(_screen);
        var input = new StringReader(typed);
        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));
        await new ChatSession(
            service,
            _host.Paths.Home,
            ChatInput.Lines(input, screen),
            ChatInput.Answers(input, screen),
            screen,
            resume,
            choice).RunAsync(_deadline.Token);
    }
}
