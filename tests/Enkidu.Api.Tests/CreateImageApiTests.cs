using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using static Enkidu.Api.Tests.ApiTestHost;

namespace Enkidu.Api.Tests;

public sealed class CreateImageApiTests : IAsyncLifetime
{
    private const string Key = "sk-or-v1-test";

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    private readonly ApiTestHost _host = new();
    private readonly ConcurrentQueue<JsonElement> _asked = new();
    private readonly DrawingModel _model = new();
    private int _priced;
    private bool _priceFails;
    private WebApplication _openRouter = null!;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        _openRouter = builder.Build();
        _openRouter.MapPost("/images", async (HttpRequest request) =>
        {
            _asked.Enqueue((await request.ReadFromJsonAsync<JsonElement>()).Clone());
            return Results.Json(new
            {
                data = new[] { new { b64_json = Convert.ToBase64String(Png), media_type = "image/png" } },
                usage = new { prompt_tokens = 10, completion_tokens = 1290, cost = 0.0387 },
            });
        });
        _openRouter.MapGet("/images/models", () => Results.Text(
            """{"data":[{"id":"google/gemini-2.5-flash-image","name":"Nano Banana"}]}""", "application/json"));
        _openRouter.MapGet("/images/models/google/gemini-2.5-flash-image/endpoints", () =>
        {
            Interlocked.Increment(ref _priced);
            return _priceFails
                ? Results.StatusCode(StatusCodes.Status500InternalServerError)
                : Results.Text(
                    """{"endpoints":[{"pricing":[{"billable":"output_image","unit":"token","cost_usd":0.00003}]}]}""", "application/json");
        });
        await _openRouter.StartAsync(Cancellation);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        await _openRouter.DisposeAsync();
    }

    private Task StartAsync(string? key = Key) => _host.StartAsync(_model, environment: name => name switch
    {
        "ENKIDU_OPENROUTER_URL" => _openRouter.Urls.Single(),
        "OPENROUTER_API_KEY" => key,
        _ => null,
    });

    [Fact]
    public async Task A_picture_is_made_with_the_chosen_model_kept_among_the_files_shown_in_the_chat_and_counted()
    {
        await StartAsync();
        var chat = await _host.CreateConversationAsync();
        var mine = Path.Combine(_host.Paths.FilesDirectory, "chat", "mine.png");
        await File.WriteAllBytesAsync(mine, Png, Cancellation);
        _model.Calls = """{"description":"A cedar forest at dawn","shape":"16:9","pictures":["mine.png"],"name":"cedar dawn"}""";

        var events = await SendAsync(chat, new PostMessageRequest("Warmer, please", ImageModel: "openrouter:vendor/painter"));

        var asked = Assert.Single(_asked);
        Assert.Equal("vendor/painter", asked.GetProperty("model").GetString());
        Assert.Equal("A cedar forest at dawn", asked.GetProperty("prompt").GetString());
        Assert.Equal("16:9", asked.GetProperty("aspect_ratio").GetString());
        Assert.Equal(
            $"data:image/png;base64,{Convert.ToBase64String(Png)}",
            asked.GetProperty("input_references")[0].GetProperty("image_url").GetProperty("url").GetString());
        Assert.Contains("Create an image", _model.Requests.First().Messages[^1].Content, StringComparison.Ordinal);
        Assert.DoesNotContain(events, entry => entry.Type == EventTypes.ApprovalRequested);

        var done = Data<ToolCompletedData>(events.Single(entry => entry.Type == EventTypes.ToolCompleted));
        Assert.False(done.Failed, done.Content);
        Assert.Contains("It cost $0.0387.", done.Content, StringComparison.Ordinal);
        var picture = Path.Combine(_host.Paths.FilesDirectory, "chat", "images", "cedar dawn.png");
        Assert.Equal(Png, await File.ReadAllBytesAsync(picture, Cancellation));

        var line = done.Content.Split('\n')[^1];
        Assert.EndsWith(", cedar dawn.png]", line, StringComparison.Ordinal);
        Assert.Equal(Png, await _host.Client.GetByteArrayAsync($"/v1/sent/{line.Split(' ')[1].TrimEnd(',')}", Cancellation));

        var usage = await _host.Client.GetFromJsonAsync<JsonElement>($"{ApiV1.Usage}?by=purpose", Cancellation);
        var drawn = usage.GetProperty("groups").EnumerateArray().Single(group => group.GetProperty("key").GetString() == UsagePurposes.Image);
        Assert.Equal(0.0387, drawn.GetProperty("costUsd").GetDouble());
    }

    [Fact]
    public async Task A_picture_from_outside_the_working_folder_is_not_sent_without_a_yes()
    {
        await StartAsync();
        var chat = await _host.CreateConversationAsync();
        var outside = Directory.CreateTempSubdirectory("enkidu-outside");
        try
        {
            var theirs = Path.Combine(outside.FullName, "theirs.png");
            await File.WriteAllBytesAsync(theirs, Png, Cancellation);
            _model.Calls = JsonSerializer.Serialize(new { description = "x", pictures = new[] { theirs } });
            using var following = await _host.FollowAsync(chat);

            await _host.PostAsync(chat, "Draw from it");
            var asked = (await following.UntilAsync(EventTypes.ApprovalRequested))[^1];

            Assert.Contains("outside the working folder, to OpenRouter", asked.Data.GetProperty("summary").GetString(), StringComparison.Ordinal);
            Assert.Empty(_asked);
        }
        finally
        {
            outside.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Enkidus_own_files_are_never_sent_as_pictures_to_start_from()
    {
        await StartAsync();
        var chat = await _host.CreateConversationAsync();
        _model.Calls = JsonSerializer.Serialize(new { description = "x", pictures = new[] { _host.Paths.SecretsFile } });

        var events = await SendAsync(chat, new PostMessageRequest("Draw from it"));

        var done = Data<ToolCompletedData>(events.Single(entry => entry.Type == EventTypes.ToolCompleted));
        Assert.Contains("never sent", done.Content, StringComparison.Ordinal);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task Without_a_key_no_picture_is_offered_or_asked_for()
    {
        await StartAsync(key: null);
        var chat = await _host.CreateConversationAsync();

        var models = await _host.Client.GetFromJsonAsync<NamedModelList>(ApiV1.ImageModels, Cancellation);
        using var refused = await _host.Client.PostAsJsonAsync(
            ApiV1.Messages(chat), new PostMessageRequest("Draw", ImageModel: EnkiduConfig.BuiltInImageModel), Cancellation);
        await SendAsync(chat, new PostMessageRequest("Hello"));

        Assert.Empty(models!.Items);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.DoesNotContain(_model.Requests.Single().Tools, tool => tool.Name == "create_image");
    }

    [Fact]
    public async Task The_image_models_are_listed_and_the_default_among_them_can_be_changed()
    {
        await StartAsync();

        // A price that cannot be had leaves its model listed, and is asked for again; one that was had is kept.
        _priceFails = true;
        var unpriced = await _host.Client.GetFromJsonAsync<NamedModelList>(ApiV1.ImageModels, Cancellation);
        _priceFails = false;
        var models = await _host.Client.GetFromJsonAsync<NamedModelList>(ApiV1.ImageModels, Cancellation);
        await _host.Client.GetFromJsonAsync<NamedModelList>(ApiV1.ImageModels, Cancellation);
        using var wrong = await _host.Client.PatchAsJsonAsync(ApiV1.ModelSettings, new SetModelSettingsRequest(ImageModel: "anthropic:claude"), Cancellation);
        using var changed = await _host.Client.PatchAsJsonAsync(ApiV1.ModelSettings, new SetModelSettingsRequest(ImageModel: "openrouter:vendor/other"), Cancellation);

        Assert.Equal([new NamedModel(EnkiduConfig.BuiltInImageModel, "Nano Banana")], unpriced!.Items);
        Assert.Equal([new NamedModel(EnkiduConfig.BuiltInImageModel, "Nano Banana", "$30 per million tokens")], models!.Items);
        Assert.Equal(2, _priced);
        Assert.Equal(EnkiduConfig.BuiltInImageModel, models.Default);
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal("openrouter:vendor/other", (await changed.Content.ReadFromJsonAsync<ModelSettings>(Cancellation))!.ImageModel);
        Assert.Equal("openrouter:vendor/other", EnkiduConfig.Load(_host.Paths).ImageModel);
    }

    private async Task<List<ConversationEvent>> SendAsync(Guid chat, PostMessageRequest message)
    {
        using var following = await _host.FollowAsync(chat);
        using var posted = await _host.Client.PostAsJsonAsync(ApiV1.Messages(chat), message, Cancellation);
        posted.EnsureSuccessStatusCode();
        return await following.UntilAsync(EventTypes.TurnCompleted);
    }

    // Calls create_image once when it is given the arguments, and answers in words otherwise.
    private sealed class DrawingModel : IChatModel
    {
        public string? Calls { get; set; }

        public ConcurrentQueue<ModelRequest> Requests { get; } = new();

        public async IAsyncEnumerable<ModelOutput> ReplyAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            Requests.Enqueue(request);
            if (Calls is { } arguments && request.Messages[^1].Role == MessageRoles.User)
            {
                yield return new ReplyToolCall(new ToolCall("1", "create_image", arguments));
            }
            else
            {
                yield return new ReplyText("Done.");
            }

            yield return new ReplyEnd("stop", null);
        }
    }
}
