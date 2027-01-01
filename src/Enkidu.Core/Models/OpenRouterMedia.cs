using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Enkidu.Contracts;

namespace Enkidu.Core.Models;

/// <summary>A picture a model made, and what making it used.</summary>
/// <param name="Model">As <c>provider:model</c>.</param>
/// <param name="Usage">Null when OpenRouter reported none.</param>
public sealed record MadeImage(byte[] Data, string Model, ModelUsage? Usage);

/// <summary>What was heard in a recording, and what hearing it used.</summary>
/// <param name="Model">As <c>provider:model</c>.</param>
/// <param name="Usage">Null when OpenRouter reported none.</param>
public sealed record Transcript(string Text, string Model, ModelUsage? Usage);

/// <summary>Makes pictures and writes out speech through OpenRouter, which has a route of its own for each.</summary>
/// <param name="http">Sends the requests.</param>
/// <param name="address">The base address of the API.</param>
/// <param name="apiKey">Looks up the key as it is set now.</param>
/// <param name="secretsFile">Where a user is told to put a missing key.</param>
/// <param name="timeLimit">How long a picture may take. Three minutes when not given.</param>
public sealed class OpenRouterMedia(HttpClient http, Uri address, Func<string?> apiKey, string secretsFile, TimeSpan? timeLimit = null)
{
    private readonly TimeSpan _timeLimit = timeLimit ?? TimeSpan.FromMinutes(3);

    private readonly string _address = address.AbsoluteUri.TrimEnd('/');

    /// <summary>The models that make pictures, as <c>provider:model</c> and what each is called.</summary>
    /// <exception cref="HttpRequestException">The list could not be had.</exception>
    /// <exception cref="JsonException">The answer was not the list.</exception>
    public Task<IReadOnlyList<(string Id, string Name)>> ImageModelsAsync(CancellationToken cancellationToken) =>
        ModelsAsync("/images/models", cancellationToken);

    /// <summary>The models that write out speech, as <see cref="ImageModelsAsync"/> gives those that make pictures.</summary>
    /// <exception cref="HttpRequestException">The list could not be had.</exception>
    /// <exception cref="JsonException">The answer was not the list.</exception>
    public Task<IReadOnlyList<(string Id, string Name)>> SpeechModelsAsync(CancellationToken cancellationToken) =>
        ModelsAsync("/audio/transcriptions/models", cancellationToken);

    private async Task<IReadOnlyList<(string Id, string Name)>> ModelsAsync(string route, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        var list = await http.GetFromJsonAsync(new Uri(_address + route), OpenRouterJson.Default.ModelNames, limit.Token);
        return [.. (list?.Data ?? []).Where(model => model.Id is { Length: > 0 }).Select(model => ($"{ProviderTable.OpenRouterName}:{model.Id}", model.Name ?? model.Id!))];
    }

    /// <param name="model">As OpenRouter names it.</param>
    /// <param name="prompt">What the picture is to show.</param>
    /// <param name="shape">Width to height, such as <c>16:9</c>; null leaves it to the model.</param>
    /// <param name="from">Pictures to start from, each with its media type.</param>
    /// <exception cref="ModelException">No picture could be had.</exception>
    public async Task<MadeImage> MakeAsync(
        string model, string prompt, string? shape, IReadOnlyList<(string MediaType, byte[] Data)> from, CancellationToken cancellationToken)
    {
        var references = from
            .Select(picture => new ImageReference("image_url", new ImageAddress($"data:{picture.MediaType};base64,{Convert.ToBase64String(picture.Data)}")))
            .ToList();
        var body = new ImageRequest(model, prompt, shape, references.Count == 0 ? null : references);
        var answer = await PostAsync(
            "/images", JsonContent.Create(body, OpenRouterJson.Default.ImageRequest), OpenRouterJson.Default.ImageResponse,
            answer => answer.Error, _timeLimit, "no picture", cancellationToken);
        try
        {
            return answer.Data?.FirstOrDefault()?.B64Json is { Length: > 0 } picture
                ? new MadeImage(Convert.FromBase64String(picture), $"{ProviderTable.OpenRouterName}:{model}", answer.Usage?.ToModelUsage())
                : throw new ModelException(TurnErrorCodes.ProviderError, "OpenRouter sent no picture.");
        }
        catch (FormatException exception)
        {
            throw new ModelException(TurnErrorCodes.ProviderError, "OpenRouter sent an answer that could not be read.", innerException: exception);
        }
    }

    /// <param name="model">As OpenRouter names it.</param>
    /// <param name="recording">The sound, as it was recorded.</param>
    /// <param name="format">What kind of file it is, such as <c>webm</c>.</param>
    /// <exception cref="ModelException">It could not be written out.</exception>
    public async Task<Transcript> HearAsync(string model, ReadOnlyMemory<byte> recording, string format, CancellationToken cancellationToken)
    {
        var body = new SpeechRequest(model, new SpeechAudio(Convert.ToBase64String(recording.Span), format));
        var answer = await PostAsync(
            "/audio/transcriptions", JsonContent.Create(body, OpenRouterJson.Default.SpeechRequest), OpenRouterJson.Default.SpeechResponse,
            answer => answer.Error, TimeSpan.FromSeconds(90), "no words", cancellationToken);
        return answer.Text is { } text
            ? new Transcript(text.Trim(), $"{ProviderTable.OpenRouterName}:{model}", answer.Usage?.ToModelUsage())
            : throw new ModelException(TurnErrorCodes.ProviderError, "OpenRouter sent no words.");
    }

    private async Task<T> PostAsync<T>(
        string route,
        HttpContent content,
        JsonTypeInfo<T> answers,
        Func<T, ChunkError?> errorOf,
        TimeSpan timeLimit,
        string missing,
        CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, _address + route) { Content = content };
        var key = OpenAiCompatibleModel.RequireKey(ProviderTable.OpenRouter, apiKey, secretsFile)!;
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeLimit);
        try
        {
            using var response = await http.SendAsync(message, limit.Token);
            if (!response.IsSuccessStatusCode)
            {
                throw await OpenAiCompatibleModel.RefusalAsync(ProviderTable.OpenRouter, response, limit.Token);
            }

            var answer = await response.Content.ReadFromJsonAsync(answers, limit.Token)
                ?? throw new ModelException(TurnErrorCodes.ProviderError, $"OpenRouter sent {missing}.");
            if (errorOf(answer) is { } error)
            {
                throw OpenAiCompatibleModel.Failure(ProviderTable.OpenRouter, error.Code.ValueKind == JsonValueKind.Number ? error.Code.GetInt32() : 500, error.Message);
            }

            return answer;
        }
        catch (JsonException exception)
        {
            throw new ModelException(TurnErrorCodes.ProviderError, "OpenRouter sent an answer that could not be read.", innerException: exception);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            throw new ModelException(
                TurnErrorCodes.ProviderUnreachable, $"OpenRouter at {address.Host} could not be reached.", innerException: exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ModelException(
                TurnErrorCodes.ProviderTimeout, $"OpenRouter sent {missing} in {timeLimit.TotalSeconds:0.##} seconds.", innerException: exception);
        }
    }
}
