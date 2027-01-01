using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Enkidu.Contracts;

namespace Enkidu.Core.Models;

/// <summary>A picture a model made, and what making it used.</summary>
/// <param name="Model">As <c>provider:model</c>.</param>
/// <param name="Usage">Null when OpenRouter reported none.</param>
public sealed record MadeImage(byte[] Data, string Model, ModelUsage? Usage);

/// <summary>Makes pictures through OpenRouter's image route.</summary>
/// <param name="http">Sends the requests.</param>
/// <param name="address">The base address of the API.</param>
/// <param name="apiKey">Looks up the key as it is set now.</param>
/// <param name="secretsFile">Where a user is told to put a missing key.</param>
/// <param name="timeLimit">How long a picture may take. Three minutes when not given.</param>
public sealed class OpenRouterImages(HttpClient http, Uri address, Func<string?> apiKey, string secretsFile, TimeSpan? timeLimit = null)
{
    private readonly TimeSpan _timeLimit = timeLimit ?? TimeSpan.FromMinutes(3);

    private readonly string _images = address.AbsoluteUri.TrimEnd('/') + "/images";

    /// <summary>The models that make pictures, as <c>provider:model</c> and what each is called.</summary>
    /// <exception cref="HttpRequestException">The list could not be had.</exception>
    /// <exception cref="JsonException">The answer was not the list.</exception>
    public async Task<IReadOnlyList<(string Id, string Name)>> ModelsAsync(CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        var list = await http.GetFromJsonAsync(new Uri(_images + "/models"), OpenRouterJson.Default.ImageModels, limit.Token);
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
        var key = OpenAiCompatibleModel.RequireKey(ProviderTable.OpenRouter, apiKey, secretsFile)!;
        var references = from
            .Select(picture => new ImageReference("image_url", new ImageAddress($"data:{picture.MediaType};base64,{Convert.ToBase64String(picture.Data)}")))
            .ToList();
        var body = new ImageRequest(model, prompt, shape, references.Count == 0 ? null : references);
        using var message = new HttpRequestMessage(HttpMethod.Post, _images)
        {
            Content = JsonContent.Create(body, OpenRouterJson.Default.ImageRequest),
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_timeLimit);
        try
        {
            using var response = await http.SendAsync(message, limit.Token);
            if (!response.IsSuccessStatusCode)
            {
                throw await OpenAiCompatibleModel.RefusalAsync(ProviderTable.OpenRouter, response, limit.Token);
            }

            var answer = await response.Content.ReadFromJsonAsync(OpenRouterJson.Default.ImageResponse, limit.Token);
            if (answer?.Error is { } error)
            {
                throw OpenAiCompatibleModel.Failure(ProviderTable.OpenRouter, error.Code.ValueKind == JsonValueKind.Number ? error.Code.GetInt32() : 500, error.Message);
            }

            return answer?.Data?.FirstOrDefault()?.B64Json is { Length: > 0 } picture
                ? new MadeImage(Convert.FromBase64String(picture), $"{ProviderTable.OpenRouterName}:{model}", answer.Usage?.ToModelUsage())
                : throw new ModelException(TurnErrorCodes.ProviderError, "OpenRouter sent no picture.");
        }
        catch (Exception exception) when (exception is JsonException or FormatException)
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
                TurnErrorCodes.ProviderTimeout, $"OpenRouter sent no picture in {_timeLimit.TotalSeconds:0.##} seconds.", innerException: exception);
        }
    }
}
