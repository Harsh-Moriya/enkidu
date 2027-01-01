using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Enkidu.Api.Tests;

/// <summary>A stand-in for the Telegram Bot API, which a test fills with updates and reads the bot's calls from.</summary>
internal sealed class StubTelegram : IAsyncDisposable
{
    public const string Token = "123456:TEST-token-of-the-stub-bot_0123456789";

    /// <summary>The token of a second bot, which has updates of its own.</summary>
    public const string SecondToken = "654321:TEST-token-of-the-second-bot_0123456789";

    private readonly WebApplication _app;
    private readonly Lock _gate = new();
    private readonly List<(long Id, bool Second, string Json)> _updates = [];
    private readonly Dictionary<string, byte[]> _files = [];
    private TaskCompletionSource _arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _lastUpdate;
    private long _lastMessage = 100;
    private long _lastIncoming = 5000;
    private (int Code, string Description)? _failNextUpdates;

    private StubTelegram(WebApplication app) => _app = app;

    public Uri Address => new(_app.Urls.Single());

    /// <summary>Every call the bot made, in order.</summary>
    public ConcurrentQueue<Call> Calls { get; } = new();

    /// <summary>The offsets that getUpdates was asked from.</summary>
    public ConcurrentQueue<long> Offsets { get; } = new();

    /// <summary>The token the stub accepts; others get Telegram's 401.</summary>
    public string AcceptedToken { get; set; } = Token;

    public static async Task<StubTelegram> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        var stub = new StubTelegram(app);
        // The route cannot say "bot" and then a token, as a token that holds "bot" would not match.
        app.MapPost("/{botToken}/{method}", (string botToken, string method, HttpRequest request) => stub.HandleAsync(botToken[3..], method, request));
        app.MapGet("/file/{botToken}/{**path}", (string path) => stub.File(path));
        await app.StartAsync();
        return stub;
    }

    public IEnumerable<Call> Of(string method) => Calls.Where(call => call.Method == method);

    /// <summary>Whether a message sent as HTML is refused the way Telegram does for tags it cannot read.</summary>
    public bool RefuseFormatting { get; set; }

    /// <summary>Every message the bot sent, in order.</summary>
    public ConcurrentQueue<Outgoing> Outbox { get; } = new();

    /// <summary>Every file the bot sent, in order.</summary>
    public ConcurrentQueue<Document> Documents { get; } = new();

    /// <summary>A message whose text holds this is refused.</summary>
    public string? RefusedText { get; set; }

    /// <summary>What every message is refused with while this is set.</summary>
    public (int Code, string Description)? FailSends { get; set; }

    /// <summary>What every call of the second bot that says or asks who it is gets refused with while this is set.</summary>
    public (int Code, string Description)? RefuseSecond { get; set; }

    /// <summary>Whether asking for updates without waiting, which takes the last ones off the queue, is refused.</summary>
    public bool RefuseConfirming { get; set; }

    /// <summary>Whether the bot's list of commands is refused.</summary>
    public bool RefuseCommands { get; set; }

    /// <summary>The name of a file that is refused when the bot sends it.</summary>
    public string? RefusedDocument { get; set; }

    /// <summary>What the bot sent to the chat, in order.</summary>
    public IReadOnlyList<string> Sent(long chatId) => [.. Outbox.Where(message => message.ChatId == chatId).Select(message => message.Text)];

    /// <summary>A person writes to the bot.</summary>
    /// <returns>The number of the message.</returns>
    public long Say(long chatId, string text, long? replyTo = null, string chatType = "private") =>
        Incoming(message => Message(message, chatId, chatType, new { text }, replyTo));

    /// <summary>A person writes to the second bot.</summary>
    public void SayToSecond(long chatId, string text, string chatType = "private")
    {
        var message = Interlocked.Increment(ref _lastIncoming);
        Update(id => new { update_id = id, message = Message(message, chatId, chatType, new { text }, replyTo: null) }, second: true);
    }

    /// <summary>What the second bot sent to the chat, in order.</summary>
    public IReadOnlyList<string> SentBySecond(long chatId) =>
        [.. Outbox.Where(message => message.ChatId == chatId && message.Bot == SecondToken).Select(message => message.Text)];

    /// <summary>A person sends something the bot cannot read, a sticker.</summary>
    public long SendSticker(long chatId) =>
        Incoming(message => Message(message, chatId, "private", new { sticker = new { file_id = "s" } }, replyTo: null));

    /// <summary>A person sends a photo, in two sizes.</summary>
    public long SendPhoto(long chatId, string? caption, byte[] small, byte[] large, long? replyTo = null)
    {
        _files["photos/small.jpg"] = small;
        _files["photos/large.jpg"] = large;
        return Incoming(message => Message(
            message,
            chatId,
            "private",
            new
            {
                caption,
                photo = new object[]
                {
                    new { file_id = "small", width = 90, height = 60, file_size = small.Length },
                    new { file_id = "large", width = 900, height = 600, file_size = large.Length },
                },
            },
            replyTo));
    }

    /// <summary>A person sends a file, as one of the kinds Telegram has, such as a document or a voice message.</summary>
    /// <param name="size">The size Telegram says the file has, when that is not what it holds.</param>
    public long SendFile(
        long chatId, string kind, string? fileName, byte[] content, string? caption = null, long? replyTo = null, long? size = null)
    {
        var id = $"file-{Interlocked.Increment(ref _lastIncoming)}";
        _files[$"photos/{id}.jpg"] = content;
        var file = new Dictionary<string, object> { ["file_id"] = id, ["file_size"] = size ?? content.Length };
        if (fileName is not null)
        {
            file["file_name"] = fileName;
        }

        var fields = new Dictionary<string, object?> { ["caption"] = caption, [kind] = file };
        return Incoming(message => Message(message, chatId, "private", fields, replyTo));
    }

    /// <summary>A person taps a button of a message.</summary>
    public void Tap(long chatId, long messageId, string data) => Update(id => new
    {
        update_id = id,
        callback_query = new { id = $"tap-{id}", data, message = new { message_id = messageId, chat = new { id = chatId, type = "private" } } },
    });

    /// <summary>The next getUpdates is refused the way Telegram does.</summary>
    public void FailUpdates(int code, string description)
    {
        lock (_gate)
        {
            _failNextUpdates = (code, description);
        }
    }

    public async Task<bool> UntilAsync(Func<bool> condition, int seconds = 15)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        return condition();
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private long Incoming(Func<long, object> make)
    {
        var message = Interlocked.Increment(ref _lastIncoming);
        Update(id => new { update_id = id, message = make(message) });
        return message;
    }

    private static object Message(long messageId, long chatId, string chatType, object content, long? replyTo)
    {
        var fields = JsonSerializer.SerializeToElement(content).EnumerateObject().ToDictionary(field => field.Name, field => (object)field.Value);
        fields["message_id"] = messageId;
        fields["chat"] = new { id = chatId, type = chatType };
        if (replyTo is { } to)
        {
            fields["reply_to_message"] = new { message_id = to };
        }

        return fields;
    }

    private long Update(Func<long, object> make, bool second = false)
    {
        lock (_gate)
        {
            var id = ++_lastUpdate;
            _updates.Add((id, second, JsonSerializer.Serialize(make(id))));
            var arrived = _arrived;
            _arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            arrived.SetResult();
            return id;
        }
    }

    private IResult File(string path) =>
        _files.TryGetValue(path, out var bytes) ? Results.Bytes(bytes, "image/jpeg") : Results.NotFound();

    private async Task<IResult> HandleAsync(string token, string method, HttpRequest request)
    {
        if (request.HasFormContentType)
        {
            return await DocumentAsync(token, method, await request.ReadFormAsync());
        }

        using var body = await JsonDocument.ParseAsync(request.Body);
        var call = new Call(method, token, body.RootElement.Clone());
        Calls.Enqueue(call);
        if (token != AcceptedToken && token != SecondToken)
        {
            return Failed(401, "Unauthorized");
        }

        if (token == SecondToken && method is "getMe" or "sendMessage" && RefuseSecond is { } turned)
        {
            return Failed(turned.Code, turned.Description);
        }

        switch (method)
        {
            case "getMe":
                return Ok(new { id = 1, username = token == SecondToken ? "enkidu_notify_bot" : "enkidu_test_bot", is_bot = true });
            case "getUpdates":
                return await UpdatesAsync(call.Body, token == SecondToken);
            case "sendMessage":
                if (RefuseFormatting && call.Body.TryGetProperty("parse_mode", out _))
                {
                    return Failed(400, "Bad Request: can't parse entities: Unsupported start tag");
                }

                if (FailSends is { } failure)
                {
                    return Failed(failure.Code, failure.Description);
                }

                if (RefusedText is { } refused && call.Body.GetProperty("text").GetString()!.Contains(refused, StringComparison.Ordinal))
                {
                    return Failed(400, "Bad Request: the message was refused");
                }

                var sent = Interlocked.Increment(ref _lastMessage);
                Outbox.Enqueue(new Outgoing(
                    call.Body.GetProperty("chat_id").GetInt64(),
                    sent,
                    call.Body.GetProperty("text").GetString()!,
                    call.Body.TryGetProperty("reply_markup", out var markup) ? markup : null,
                    token));
                return Ok(new { message_id = sent });
            case "getFile":
                var id = call.Body.GetProperty("file_id").GetString();
                return Ok(new { file_id = id, file_path = $"photos/{id}.jpg", file_size = _files.GetValueOrDefault($"photos/{id}.jpg")?.Length ?? 0 });
            case "setMyCommands" when RefuseCommands:
                return Failed(400, "Bad Request: BOT_COMMAND_INVALID");
            default:
                return Ok(true);
        }
    }

    // A file the bot uploads, which comes as a form and not as JSON.
    private async Task<IResult> DocumentAsync(string token, string method, IFormCollection form)
    {
        var file = form.Files["document"]!;
        using var content = new MemoryStream();
        await file.CopyToAsync(content);
        var chatId = long.Parse(form["chat_id"]!, System.Globalization.CultureInfo.InvariantCulture);
        Calls.Enqueue(new Call(method, token, JsonSerializer.SerializeToElement(new { chat_id = chatId })));
        if (RefusedDocument == file.FileName)
        {
            return Failed(400, "Bad Request: the file was refused");
        }

        var sent = Interlocked.Increment(ref _lastMessage);
        Documents.Enqueue(new Document(chatId, sent, file.FileName, content.ToArray(), (string?)form["caption"], token));
        return Ok(new { message_id = sent });
    }

    private async Task<IResult> UpdatesAsync(JsonElement body, bool second)
    {
        var offset = body.GetProperty("offset").GetInt64();
        Offsets.Enqueue(offset);
        if (RefuseConfirming && body.GetProperty("timeout").GetInt32() == 0)
        {
            return Failed(502, "Bad Gateway");
        }

        TaskCompletionSource arrived;
        lock (_gate)
        {
            if (_failNextUpdates is { } failure)
            {
                _failNextUpdates = null;
                return Failed(failure.Code, failure.Description);
            }

            // As Telegram does, what is asked past is forgotten.
            _updates.RemoveAll(update => update.Second == second && update.Id < offset);
            var due = _updates.Where(update => update.Second == second && update.Id >= offset).Select(update => JsonDocument.Parse(update.Json).RootElement).ToList();
            if (due.Count > 0)
            {
                return Ok(due);
            }

            arrived = _arrived;
        }

        // A real long poll waits for the timeout, which a test does not.
        await Task.WhenAny(arrived.Task, Task.Delay(500));
        return Ok(Array.Empty<object>());
    }

    private static IResult Ok(object result) => Results.Json(new { ok = true, result });

    private static IResult Failed(int code, string description) =>
        Results.Json(new { ok = false, error_code = code, description }, statusCode: code);

    /// <summary>A message the bot sent, with the keyboard that came with it.</summary>
    public sealed record Outgoing(long ChatId, long Id, string Text, JsonElement? Markup, string Bot);

    /// <summary>A file the bot sent.</summary>
    public sealed record Document(long ChatId, long Id, string Name, byte[] Content, string? Caption, string Bot);

    /// <summary>A call of the bot to the Bot API.</summary>
    public sealed record Call(string Method, string Token, JsonElement Body);
}
