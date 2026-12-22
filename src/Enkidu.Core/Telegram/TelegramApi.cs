using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Enkidu.Core.Telegram;

/// <summary>The Bot API refused a call.</summary>
/// <param name="code">Telegram's error code, which is an HTTP status.</param>
/// <param name="retryAfter">The seconds to wait before trying again, when Telegram said.</param>
public sealed class TelegramException(int code, string description, int? retryAfter = null) : Exception(description)
{
    public int Code => code;

    public int? RetryAfter => retryAfter;

    /// <summary>Another program is getting this bot's updates, or a webhook is set.</summary>
    public bool IsConflict => code == 409;

    /// <summary>The token is not one of a bot.</summary>
    public bool IsRejectedToken => code is 401 or 404;

    /// <summary>The text could not be read as HTML, such as for tags that do not nest.</summary>
    public bool IsBadFormatting => code == 400 && Message.Contains("parse entities", StringComparison.OrdinalIgnoreCase);
}

/// <param name="Id">The bot's own number.</param>
/// <param name="UserName">The name people find it by, without the @.</param>
public sealed record TelegramBotInfo(long Id, string UserName);

/// <param name="Id">Telegram's number for the update, which only grows.</param>
public sealed record TelegramUpdate(long Id, TelegramMessage? Message, TelegramCallback? Callback);

/// <param name="Private">Whether the chat is one with a single person.</param>
/// <param name="ReplyTo">The message this one answers, when it is a reply.</param>
/// <param name="Photos">The sizes of a photo that was sent, smallest first; empty when none.</param>
/// <param name="File">A file that was sent, such as a document or a voice message; a photo is not one.</param>
public sealed record TelegramMessage(
    long Id, long ChatId, bool Private, string? Text, string? Caption, long? ReplyTo, IReadOnlyList<TelegramPhoto> Photos,
    TelegramFile? File = null);

/// <param name="Name">The name its sender's device gave it, or one that says what kind it is.</param>
/// <param name="Bytes">Its size, where Telegram says it.</param>
public sealed record TelegramFile(string FileId, string Name, long? Bytes);

public sealed record TelegramPhoto(string FileId, int Width, int Height, long? Bytes);

/// <summary>A tap on a button of a message the bot sent.</summary>
public sealed record TelegramCallback(string Id, long ChatId, long MessageId, string Data);

public sealed record TelegramButton(string Text, string Data);

/// <summary>
/// The calls of the Telegram Bot API that the bot makes, over an <see cref="HttpClient"/> with no timeout of its own. The token is in
/// every address, so what is written or logged about a failure must not hold the address.
/// </summary>
/// <param name="address">Where the Bot API is, such as <c>https://api.telegram.org/</c>.</param>
/// <param name="token">The bot's token, read for each call so that a changed one applies.</param>
public sealed class TelegramApi(HttpClient http, Uri address, Func<string?> token)
{
    /// <summary>Telegram refuses to send a file of more than this many bytes to a bot.</summary>
    public const long FileLimit = 20 * 1024 * 1024;

    /// <summary>Telegram takes no file of more than this many bytes from a bot.</summary>
    public const long UploadLimit = 50 * 1024 * 1024;

    private static readonly TimeSpan CallLimit = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan UploadTime = TimeSpan.FromMinutes(5);

    public async Task<TelegramBotInfo> GetMeAsync(CancellationToken cancellationToken)
    {
        var result = await CallAsync("getMe", _ => { }, CallLimit, cancellationToken);
        return new TelegramBotInfo(result.GetProperty("id").GetInt64(), result.GetProperty("username").GetString()!);
    }

    /// <summary>Waits up to <paramref name="waitSeconds"/> for updates numbered from <paramref name="offset"/>.</summary>
    public async Task<IReadOnlyList<TelegramUpdate>> GetUpdatesAsync(long offset, int waitSeconds, CancellationToken cancellationToken)
    {
        var result = await CallAsync(
            "getUpdates",
            writer =>
            {
                writer.WriteNumber("offset", offset);
                writer.WriteNumber("timeout", waitSeconds);
                writer.WriteStartArray("allowed_updates");
                writer.WriteStringValue("message");
                writer.WriteStringValue("callback_query");
                writer.WriteEndArray();
            },
            TimeSpan.FromSeconds(waitSeconds) + CallLimit,
            cancellationToken);
        return [.. result.EnumerateArray().Select(ReadUpdate).OfType<TelegramUpdate>()];
    }

    /// <param name="html">Whether the text is HTML in Telegram's small set of tags, shown without a preview of its links.</param>
    /// <returns>The number of the message that was sent.</returns>
    public async Task<long> SendMessageAsync(
        long chatId, string text, CancellationToken cancellationToken, IReadOnlyList<IReadOnlyList<TelegramButton>>? buttons = null, bool html = false)
    {
        var result = await CallAsync(
            "sendMessage",
            writer =>
            {
                writer.WriteNumber("chat_id", chatId);
                writer.WriteString("text", text);
                if (html)
                {
                    writer.WriteString("parse_mode", "HTML");
                    writer.WriteStartObject("link_preview_options");
                    writer.WriteBoolean("is_disabled", true);
                    writer.WriteEndObject();
                }

                if (buttons is not null)
                {
                    WriteKeyboard(writer, buttons);
                }
            },
            CallLimit,
            cancellationToken);
        return result.GetProperty("message_id").GetInt64();
    }

    /// <summary>Shows "typing" in the chat for a few seconds.</summary>
    public async Task SendTypingAsync(long chatId, CancellationToken cancellationToken) => await CallAsync(
        "sendChatAction",
        writer =>
        {
            writer.WriteNumber("chat_id", chatId);
            writer.WriteString("action", "typing");
        },
        CallLimit,
        cancellationToken);

    /// <summary>Tells Telegram a button was seen, which stops the spinner on it.</summary>
    /// <param name="text">A few words shown briefly to the person who pressed it.</param>
    public async Task AnswerCallbackAsync(string callbackId, CancellationToken cancellationToken, string? text = null) => await CallAsync(
        "answerCallbackQuery",
        writer =>
        {
            writer.WriteString("callback_query_id", callbackId);
            if (text is not null)
            {
                writer.WriteString("text", text);
            }
        },
        CallLimit,
        cancellationToken);

    /// <summary>Sets the commands Telegram lists when a person types a slash to the bot.</summary>
    public async Task SetCommandsAsync(
        IReadOnlyList<(string Command, string Description)> commands, CancellationToken cancellationToken) => await CallAsync(
        "setMyCommands",
        writer =>
        {
            writer.WriteStartArray("commands");
            foreach (var (command, description) in commands)
            {
                writer.WriteStartObject();
                writer.WriteString("command", command);
                writer.WriteString("description", description);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        },
        CallLimit,
        cancellationToken);

    /// <summary>Puts other buttons under a message, or none, and leaves its text as it is.</summary>
    public async Task EditButtonsAsync(
        long chatId, long messageId, IReadOnlyList<IReadOnlyList<TelegramButton>> buttons, CancellationToken cancellationToken) => await CallAsync(
        "editMessageReplyMarkup",
        writer =>
        {
            writer.WriteNumber("chat_id", chatId);
            writer.WriteNumber("message_id", messageId);
            WriteKeyboard(writer, buttons);
        },
        CallLimit,
        cancellationToken);

    /// <summary>Downloads a file a person sent, or null when it is more than <see cref="FileLimit"/> bytes.</summary>
    public async Task<byte[]?> DownloadAsync(string fileId, CancellationToken cancellationToken)
    {
        var file = await CallAsync("getFile", writer => writer.WriteString("file_id", fileId), CallLimit, cancellationToken);
        if (file.TryGetProperty("file_size", out var size) && size.GetInt64() > FileLimit)
        {
            return null;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        using var response = await http.GetAsync(
            Endpoint($"file/bot{Token()}/{file.GetProperty("file_path").GetString()}"), HttpCompletionOption.ResponseContentRead, deadline.Token);
        if (!response.IsSuccessStatusCode)
        {
            throw new TelegramException((int)response.StatusCode, "The file could not be downloaded.");
        }

        return await response.Content.ReadAsByteArrayAsync(deadline.Token);
    }

    /// <summary>Sends a file, of at most <see cref="UploadLimit"/> bytes, as a document.</summary>
    /// <returns>The number of the message that was sent.</returns>
    public async Task<long> SendDocumentAsync(
        long chatId, string fileName, Stream content, string? caption, CancellationToken cancellationToken)
    {
        // Written by hand, as the header .NET makes encodes a name outside ASCII in a way Telegram shows as it is.
        var safe = fileName.Replace('"', '_').Replace('\r', '_').Replace('\n', '_');
        var file = new StreamContent(content);
        file.Headers.TryAddWithoutValidation("Content-Disposition", $"form-data; name=\"document\"; filename=\"{safe}\"");
        using var form = new MultipartFormDataContent { HeaderEncodingSelector = (_, _) => Encoding.UTF8 };
        form.Add(new StringContent(chatId.ToString(CultureInfo.InvariantCulture)), "chat_id");
        form.Add(file);
        if (caption is not null)
        {
            form.Add(new StringContent(caption), "caption");
        }

        var result = await PostAsync("sendDocument", form, UploadTime, cancellationToken);
        return result.GetProperty("message_id").GetInt64();
    }

    private static void WriteKeyboard(Utf8JsonWriter writer, IReadOnlyList<IReadOnlyList<TelegramButton>> buttons)
    {
        writer.WriteStartObject("reply_markup");
        writer.WriteStartArray("inline_keyboard");
        foreach (var row in buttons)
        {
            writer.WriteStartArray();
            foreach (var button in row)
            {
                writer.WriteStartObject();
                writer.WriteString("text", button.Text);
                writer.WriteString("callback_data", button.Data);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    // Written out, as a relative address that starts with "bot123:" would be read as one with a scheme.
    private Uri Endpoint(string path) => new($"{address.ToString().TrimEnd('/')}/{path}");

    private string Token() => token() ?? throw new TelegramException(401, "No bot token is set.");

    private async Task<JsonElement> CallAsync(
        string method, Action<Utf8JsonWriter> write, TimeSpan limit, CancellationToken cancellationToken)
    {
        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }

        using var json = new ByteArrayContent(body.ToArray()) { Headers = { ContentType = new MediaTypeHeaderValue("application/json") } };
        return await PostAsync(method, json, limit, cancellationToken);
    }

    private async Task<JsonElement> PostAsync(string method, HttpContent content, TimeSpan limit, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint($"bot{Token()}/{method}")) { Content = content };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(limit);
        using var response = await http.SendAsync(request, deadline.Token);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(deadline.Token));
        }
        catch (JsonException)
        {
            // A proxy or a gateway answering in the Bot API's place.
            throw new TelegramException((int)response.StatusCode, "The answer was not one of the Bot API's.");
        }

        using var _ = document;
        var root = document.RootElement;
        if (root.TryGetProperty("ok", out var ok) && ok.GetBoolean())
        {
            return root.GetProperty("result").Clone();
        }

        var retry = root.TryGetProperty("parameters", out var parameters) && parameters.TryGetProperty("retry_after", out var after)
            ? after.GetInt32()
            : (int?)null;
        throw new TelegramException(
            root.TryGetProperty("error_code", out var code) ? code.GetInt32() : (int)response.StatusCode,
            root.TryGetProperty("description", out var description) ? description.GetString() ?? "" : "Telegram refused the call.",
            retry);
    }

    private static TelegramUpdate? ReadUpdate(JsonElement update)
    {
        var id = update.GetProperty("update_id").GetInt64();
        if (update.TryGetProperty("message", out var message))
        {
            var chat = message.GetProperty("chat");
            return new TelegramUpdate(
                id,
                new TelegramMessage(
                    message.GetProperty("message_id").GetInt64(),
                    chat.GetProperty("id").GetInt64(),
                    chat.GetProperty("type").GetString() == "private",
                    Text(message, "text"),
                    Text(message, "caption"),
                    message.TryGetProperty("reply_to_message", out var reply) ? reply.GetProperty("message_id").GetInt64() : null,
                    message.TryGetProperty("photo", out var photos) ? [.. photos.EnumerateArray().Select(ReadPhoto)] : [],
                    ReadFile(message)),
                null);
        }

        if (update.TryGetProperty("callback_query", out var callback) && callback.TryGetProperty("message", out var source)
            && Text(callback, "data") is { } data)
        {
            return new TelegramUpdate(
                id,
                null,
                new TelegramCallback(
                    callback.GetProperty("id").GetString()!,
                    source.GetProperty("chat").GetProperty("id").GetInt64(),
                    source.GetProperty("message_id").GetInt64(),
                    data));
        }

        // An update of a kind the bot does not use is still taken, so that it is not sent again.
        return new TelegramUpdate(id, null, null);
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // The kinds of message that carry a file, each with the name it goes by when the sender gave it none. An animation
    // is also sent as a document, which comes first.
    private static readonly (string Kind, string Name)[] FileKinds =
    [
        ("document", "file"), ("audio", "audio.mp3"), ("voice", "voice.ogg"), ("video", "video.mp4"),
        ("video_note", "video.mp4"), ("animation", "animation.mp4"),
    ];

    private static TelegramFile? ReadFile(JsonElement message)
    {
        foreach (var (kind, name) in FileKinds)
        {
            if (message.TryGetProperty(kind, out var file))
            {
                return new TelegramFile(
                    file.GetProperty("file_id").GetString()!,
                    Text(file, "file_name") ?? name,
                    file.TryGetProperty("file_size", out var size) ? size.GetInt64() : null);
            }
        }

        return null;
    }

    private static TelegramPhoto ReadPhoto(JsonElement photo) => new(
        photo.GetProperty("file_id").GetString()!,
        photo.GetProperty("width").GetInt32(),
        photo.GetProperty("height").GetInt32(),
        photo.TryGetProperty("file_size", out var size) ? size.GetInt64() : null);
}
