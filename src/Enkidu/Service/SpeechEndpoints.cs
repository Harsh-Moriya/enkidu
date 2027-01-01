using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serilog.Core;

namespace Enkidu.Service;

internal static class SpeechEndpoints
{
    // Five minutes as a phone records them are a few megabytes.
    private const int LargestRecording = 20 * 1024 * 1024;

    public static void MapSpeech(
        this WebApplication app,
        OpenRouterMedia media,
        Dictation dictation,
        ConversationLibrary library,
        LiveModels live,
        Func<bool> hasKey,
        Logger logger)
    {
        app.MapGet(ApiV1.SpeechModels, (CancellationToken cancellationToken) =>
            ModelEndpoints.ListedAsync(hasKey, media.SpeechModelsAsync, () => live.Speech, "speech", cancellationToken));

        app.MapPost(ApiV1.Speech, async Task<IResult> (HttpContext context, Guid? conversationId, CancellationToken cancellationToken) =>
        {
            if (FormatOf(context.Request.ContentType) is not { } format)
            {
                return Invalid("Send the recording as the body, with a Content-Type of audio/webm, mp4, ogg, mpeg, wav, aac or flac.");
            }

            if (!hasKey())
            {
                return Invalid("Speech cannot be written out, as OpenRouter has no key.");
            }

            if (conversationId is { } chat && library.Summary(chat) is null)
            {
                return ApiProblems.Result(
                    StatusCodes.Status404NotFound, ErrorCodes.ConversationNotFound, $"There is no conversation {chat}.");
            }

            var recording = new MemoryStream();
            var part = new byte[64 * 1024];
            int read;
            while ((read = await context.Request.Body.ReadAsync(part, cancellationToken)) > 0)
            {
                if (recording.Length + read > LargestRecording)
                {
                    return ApiProblems.Result(
                        StatusCodes.Status413PayloadTooLarge, ErrorCodes.InvalidRequest,
                        $"A recording may have at most {LargestRecording / (1024 * 1024)} MB.");
                }

                recording.Write(part, 0, read);
            }

            if (recording.Length == 0)
            {
                return Invalid("The recording is empty.");
            }

            try
            {
                var text = await dictation.WriteOutAsync(
                    recording.GetBuffer().AsMemory(0, (int)recording.Length), format, conversationId, cancellationToken);
                logger.Information("A recording of {Bytes} bytes was written out", recording.Length);
                return TypedResults.Ok(new SpeechText(text));
            }
            catch (ModelException failure)
            {
                return ApiProblems.Result(StatusCodes.Status502BadGateway, ErrorCodes.ModelsUnavailable, failure.Message);
            }
        });
    }

    // The kind of file by OpenRouter's name for it, from what the recorder says it made, such as audio/webm;codecs=opus.
    private static string? FormatOf(string? contentType) => contentType?.Split(';')[0].Trim().ToLowerInvariant() switch
    {
        "audio/webm" => "webm",
        "audio/ogg" => "ogg",
        "audio/mp4" or "audio/m4a" or "audio/x-m4a" => "m4a",
        "audio/mpeg" => "mp3",
        "audio/wav" or "audio/x-wav" => "wav",
        "audio/aac" => "aac",
        "audio/flac" => "flac",
        _ => null,
    };

    private static IResult Invalid(string detail) =>
        ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, detail);
}
