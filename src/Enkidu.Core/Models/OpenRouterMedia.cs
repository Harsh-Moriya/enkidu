using System.Collections.Concurrent;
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

/// <summary>A model that does one of these jobs.</summary>
/// <param name="Id">As <c>provider:model</c>.</param>
/// <param name="Price">In words; null when none could be had, or it could not be told what it is for.</param>
public sealed record MediaModel(string Id, string Name, string? Price);

/// <summary>Makes pictures and writes out speech through OpenRouter, which has a route of its own for each.</summary>
/// <param name="http">Sends the requests.</param>
/// <param name="address">The base address of the API.</param>
/// <param name="apiKey">Looks up the key as it is set now.</param>
/// <param name="secretsFile">Where a user is told to put a missing key.</param>
/// <param name="timeLimit">How long a picture may take. Three minutes when not given.</param>
public sealed class OpenRouterMedia(HttpClient http, Uri address, Func<string?> apiKey, string secretsFile, TimeSpan? timeLimit = null)
{
    // How long a list waits for its prices, and how long one is believed.
    private static readonly TimeSpan PricesLimit = TimeSpan.FromSeconds(6);

    private const long PricesKeptFor = 60 * 60 * 1000;

    private readonly TimeSpan _timeLimit = timeLimit ?? TimeSpan.FromMinutes(3);

    private readonly string _address = address.AbsoluteUri.TrimEnd('/');

    // A picture model's price is a request of its own, so each is kept for a while.
    private readonly ConcurrentDictionary<string, (long At, string? Price)> _picturePrices = new(StringComparer.Ordinal);

    /// <summary>The models that make pictures. A price that cannot be had leaves the model without one.</summary>
    /// <exception cref="HttpRequestException">The list could not be had.</exception>
    /// <exception cref="JsonException">The answer was not the list.</exception>
    public async Task<IReadOnlyList<MediaModel>> ImageModelsAsync(CancellationToken cancellationToken)
    {
        var models = await ModelsAsync("/images/models", cancellationToken);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(PricesLimit);
        var unpriced = models.Where(model =>
            !_picturePrices.TryGetValue(model.Id!, out var kept) || Environment.TickCount64 - kept.At > PricesKeptFor);
        try
        {
            await Parallel.ForEachAsync(
                unpriced,
                new ParallelOptions { MaxDegreeOfParallelism = 12, CancellationToken = limit.Token },
                async (model, token) =>
                {
                    try
                    {
                        var priced = await http.GetFromJsonAsync(
                            new Uri($"{_address}/images/models/{model.Id}/endpoints"), OpenRouterJson.Default.ImageEndpoints, token);
                        _picturePrices[model.Id!] = (Environment.TickCount64, MediaPrices.Picture(priced?.Endpoints));
                    }
                    catch (Exception exception) when (exception is HttpRequestException or JsonException)
                    {
                        // The list is of more use without this price than not at all; it is asked for again next time.
                    }
                });
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Prices that did not come in time are asked for again with the next list.
        }

        return [.. models.Select(model => Listed(model, _picturePrices.TryGetValue(model.Id!, out var kept) ? kept.Price : null))];
    }

    /// <summary>The models that write out speech, as <see cref="ImageModelsAsync"/> gives those that make pictures.</summary>
    /// <exception cref="HttpRequestException">The list could not be had.</exception>
    /// <exception cref="JsonException">The answer was not the list.</exception>
    public async Task<IReadOnlyList<MediaModel>> SpeechModelsAsync(CancellationToken cancellationToken)
    {
        var models = await ModelsAsync("/audio/transcriptions/models", cancellationToken);
        // The prices are in the list of all models, which says which of them write out speech.
        var prices = new Dictionary<string, TokenPrices>(StringComparer.Ordinal);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(PricesLimit);
        try
        {
            var priced = await http.GetFromJsonAsync(
                new Uri(_address + "/models?output_modalities=transcription"), OpenRouterJson.Default.PricedModels, limit.Token);
            foreach (var model in priced?.Data ?? [])
            {
                if (model is { Id: { } id, Pricing: { } pricing })
                {
                    prices[id] = pricing;
                }
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // Listed without prices.
        }

        return
        [
            .. models.Select(model => Listed(model, prices.TryGetValue(model.Id!, out var price)
                ? MediaPrices.Speech(
                    price.Prompt, price.Completion,
                    model.Endpoints.ValueKind == JsonValueKind.Array && model.Endpoints.GetArrayLength() > 1)
                : null)),
        ];
    }

    private static MediaModel Listed(ModelName model, string? price) =>
        new($"{ProviderTable.OpenRouterName}:{model.Id}", model.Name ?? model.Id!, price);

    private async Task<IReadOnlyList<ModelName>> ModelsAsync(string route, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        var list = await http.GetFromJsonAsync(new Uri(_address + route), OpenRouterJson.Default.ModelNames, limit.Token);
        return [.. (list?.Data ?? []).Where(model => model.Id is { Length: > 0 })];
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
