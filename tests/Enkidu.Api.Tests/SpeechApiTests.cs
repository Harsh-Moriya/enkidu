using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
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

public sealed class SpeechApiTests : IAsyncLifetime
{
    private const string Heard = "um remind me uh tomorrow to call the electrician";

    private static readonly byte[] Sound = [1, 2, 3, 4, 5];

    private readonly ApiTestHost _host = new();
    private readonly ConcurrentQueue<JsonElement> _asked = new();
    private readonly TidyingModel _model = new();
    private WebApplication _openRouter = null!;
    private int _status = StatusCodes.Status200OK;
    private int _pricesStatus = StatusCodes.Status200OK;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        _openRouter = builder.Build();
        _openRouter.MapPost("/audio/transcriptions", async (HttpRequest request) =>
        {
            _asked.Enqueue((await request.ReadFromJsonAsync<JsonElement>()).Clone());
            return _status == StatusCodes.Status200OK
                ? Results.Json(new { text = $" {Heard} ", usage = new { seconds = 3.5, input_tokens = 83, output_tokens = 30, cost = 0.0005 } })
                : Results.StatusCode(_status);
        });
        _openRouter.MapGet("/audio/transcriptions/models", () => Results.Text(
            """{"data":[{"id":"openai/whisper-large-v3-turbo","name":"Whisper Large V3 Turbo"}]}""", "application/json"));
        _openRouter.MapGet("/models", (string output_modalities) => _pricesStatus != StatusCodes.Status200OK
            ? Results.StatusCode(_pricesStatus)
            : Results.Text(
                """{"data":[{"id":"openai/whisper-large-v3-turbo","pricing":{"prompt":"0.00000333","completion":"0"}}]}""", "application/json"));
        await _openRouter.StartAsync(Cancellation);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        await _openRouter.DisposeAsync();
    }

    private Task StartAsync(string? key = "sk-or-v1-test") => _host.StartAsync(_model, environment: name => name switch
    {
        "ENKIDU_OPENROUTER_URL" => _openRouter.Urls.Single(),
        "OPENROUTER_API_KEY" => key,
        _ => null,
    });

    [Fact]
    public async Task A_recording_is_written_out_tidied_and_counted_whether_or_not_there_is_a_chat_yet()
    {
        await StartAsync();
        var chat = await _host.CreateConversationAsync();
        _model.Says = "Remind me tomorrow to call the electrician.";

        var before = await SayAsync(ApiV1.Speech, "audio/webm;codecs=opus");
        var within = await SayAsync($"{ApiV1.Speech}?conversationId={chat}", "audio/mp4");

        Assert.Equal(_model.Says, before.Text);
        Assert.Equal(_model.Says, within.Text);
        Assert.Equal(["webm", "m4a"], _asked.Select(asked => asked.GetProperty("input_audio").GetProperty("format").GetString()));
        var first = _asked.First();
        Assert.Equal("openai/whisper-large-v3-turbo", first.GetProperty("model").GetString());
        Assert.Equal(Convert.ToBase64String(Sound), first.GetProperty("input_audio").GetProperty("data").GetString());
        Assert.Contains($"<speech>\n{Heard}\n</speech>", _model.Requests.First().Messages.Single().Content, StringComparison.Ordinal);

        var spoken = (await GroupsAsync("purpose")).Single(group => group.GetProperty("key").GetString() == UsagePurposes.Speech);
        Assert.Equal(4, spoken.GetProperty("calls").GetInt32());
        var chats = (await GroupsAsync("chat")).Select(group => group.GetProperty("key").GetString()).Order();
        Assert.Equal(["", chat.ToString()], chats);
        // The chat is the lead agent's; what was said before there was one is nobody's.
        var agents = (await GroupsAsync("agent"))
            .Select(group => (Outside: group.GetProperty("key").GetString() == "", Calls: group.GetProperty("calls").GetInt32()))
            .Order();
        Assert.Equal([(false, 2), (true, 2)], agents);
    }

    [Theory]
    [InlineData("off")]
    [InlineData("fails")]
    [InlineData("answers")]
    public async Task The_words_are_given_as_heard_when_they_are_not_to_be_or_cannot_be_tidied(string tidying)
    {
        await StartAsync();
        if (tidying == "off")
        {
            using var changed = await _host.Client.PatchAsJsonAsync(ApiV1.ModelSettings, new SetModelSettingsRequest(TidiesSpeech: false), Cancellation);
            changed.EnsureSuccessStatusCode();
        }

        _model.Says = tidying == "answers" ? string.Concat(Enumerable.Repeat("Certainly, I will set that reminder for you. ", 5)) : null;

        var said = await SayAsync(ApiV1.Speech, "audio/ogg");

        Assert.Equal(Heard, said.Text);
        Assert.Equal(tidying == "off" ? 0 : 1, _model.Requests.Count);
    }

    [Fact]
    public async Task What_cannot_be_written_out_is_refused_and_a_failing_provider_is_said()
    {
        await StartAsync();

        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(ApiV1.Speech, "text/plain", Sound));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(ApiV1.Speech, "audio/webm", []));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync($"{ApiV1.Speech}?conversationId={Guid.CreateVersion7()}", "audio/webm", Sound));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await StatusAsync(ApiV1.Speech, "audio/webm", new byte[(20 * 1024 * 1024) + 1]));
        Assert.Empty(_asked);
        _status = StatusCodes.Status500InternalServerError;
        Assert.Equal(HttpStatusCode.BadGateway, await StatusAsync(ApiV1.Speech, "audio/webm", Sound));
    }

    [Fact]
    public async Task Without_a_key_nothing_is_written_out_and_no_model_is_listed()
    {
        await StartAsync(key: null);

        var models = await _host.Client.GetFromJsonAsync<NamedModelList>(ApiV1.SpeechModels, Cancellation);

        Assert.Empty(models!.Items);
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(ApiV1.Speech, "audio/webm", Sound));
    }

    [Fact]
    public async Task The_speech_model_and_the_tidying_can_be_changed()
    {
        await StartAsync();

        var models = await _host.Client.GetFromJsonAsync<NamedModelList>(ApiV1.SpeechModels, Cancellation);
        using var wrong = await _host.Client.PatchAsJsonAsync(ApiV1.ModelSettings, new SetModelSettingsRequest(SpeechModel: "anthropic:claude"), Cancellation);
        using var off = await _host.Client.PatchAsJsonAsync(
            ApiV1.ModelSettings, new SetModelSettingsRequest(SpeechModel: "openrouter:vendor/ear", TidiesSpeech: false), Cancellation);
        var saved = EnkiduConfig.Load(_host.Paths);
        using var on = await _host.Client.PatchAsJsonAsync(ApiV1.ModelSettings, new SetModelSettingsRequest(TidiesSpeech: true), Cancellation);

        Assert.Equal([new NamedModel(EnkiduConfig.BuiltInSpeechModel, "Whisper Large V3 Turbo", "$0.012 an hour of sound")], models!.Items);

        _pricesStatus = StatusCodes.Status500InternalServerError;
        var unpriced = await _host.Client.GetFromJsonAsync<NamedModelList>(ApiV1.SpeechModels, Cancellation);

        Assert.Equal([new NamedModel(EnkiduConfig.BuiltInSpeechModel, "Whisper Large V3 Turbo")], unpriced!.Items);
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.False((await off.Content.ReadFromJsonAsync<ModelSettings>(Cancellation))!.TidiesSpeech);
        Assert.Equal(("openrouter:vendor/ear", false), (saved.SpeechModel, saved.TidiesSpeech));
        Assert.True((await on.Content.ReadFromJsonAsync<ModelSettings>(Cancellation))!.TidiesSpeech);
        Assert.DoesNotContain("tidy_speech", await File.ReadAllTextAsync(_host.Paths.ConfigFile, Cancellation), StringComparison.Ordinal);
    }

    private async Task<HttpResponseMessage> PostAsync(string address, string type, byte[] sound)
    {
        var content = new ByteArrayContent(sound);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(type);
        return await _host.Client.PostAsync(address, content, Cancellation);
    }

    private async Task<SpeechText> SayAsync(string address, string type)
    {
        using var answer = await PostAsync(address, type, Sound);
        answer.EnsureSuccessStatusCode();
        return (await answer.Content.ReadFromJsonAsync<SpeechText>(Cancellation))!;
    }

    private async Task<HttpStatusCode> StatusAsync(string address, string type, byte[] sound)
    {
        using var answer = await PostAsync(address, type, sound);
        return answer.StatusCode;
    }

    private async Task<IEnumerable<JsonElement>> GroupsAsync(string by) =>
        (await _host.Client.GetFromJsonAsync<JsonElement>($"{ApiV1.Usage}?by={by}", Cancellation)).GetProperty("groups").EnumerateArray();

    // Says what it is told to, and fails when told nothing.
    private sealed class TidyingModel : IChatModel
    {
        public string? Says { get; set; }

        public ConcurrentQueue<ModelRequest> Requests { get; } = new();

        public async IAsyncEnumerable<ModelOutput> ReplyAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            Requests.Enqueue(request);
            yield return new ReplyText(Says ?? throw new ModelException(TurnErrorCodes.ProviderError, "No."));
            yield return new ReplyEnd("stop", new ModelUsage(100, 10, 0.0001));
        }
    }
}
