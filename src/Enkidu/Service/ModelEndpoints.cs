using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serilog.Core;

namespace Enkidu.Service;

internal static class ModelEndpoints
{
    private const int LongestList = 1000;

    public static void MapModels(this WebApplication app, ModelCatalog catalog, LiveModels live) =>
        app.MapGet(ApiV1.Models, async Task<IResult> (string? query, int? limit, CancellationToken cancellationToken) =>
        {
            if (limit is < 1 or > LongestList)
            {
                return ApiProblems.Result(
                    StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, $"limit must be from 1 to {LongestList}.");
            }

            IReadOnlyList<ModelInfo> models;
            try
            {
                models = await catalog.ListAsync(cancellationToken);
            }
            catch (ModelCatalogException failure)
            {
                return ApiProblems.Result(StatusCodes.Status502BadGateway, ErrorCodes.ModelsUnavailable, failure.Message);
            }

            // Every word must be somewhere in the id or the name.
            var words = (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var found = models.Where(model => words.All(word =>
                model.Id.Contains(word, StringComparison.OrdinalIgnoreCase) || model.Name.Contains(word, StringComparison.OrdinalIgnoreCase)));
            return TypedResults.Ok(new ModelList([.. found.Take(limit ?? LongestList)], live.Default));
        });

    /// <summary>The models used where none is named, which can be changed while the service runs.</summary>
    public static void MapModelSettings(this WebApplication app, ModelCatalog catalog, LiveModels live, Logger logger)
    {
        app.MapGet(ApiV1.ModelSettings, () => Of(live));
        app.MapPatch(ApiV1.ModelSettings, async Task<IResult> (SetModelSettingsRequest request, CancellationToken cancellationToken) =>
        {
            var defaultModel = request.DefaultModel?.Trim();
            var cheapModel = request.CheapModel?.Trim();
            var reasoning = request.Reasoning?.Trim();
            var imageModel = request.ImageModel?.Trim();
            var speechModel = request.SpeechModel?.Trim();
            foreach (var model in new[] { defaultModel, cheapModel })
            {
                if (model is { Length: > 0 } && await ProblemAsync(model, catalog, cancellationToken) is { } problem)
                {
                    return Invalid(problem);
                }
            }

            if (reasoning is not (null or "" or "off" or "default"))
            {
                return Invalid("reasoning must be off, default or empty.");
            }

            if (imageModel is { Length: > 0 } && ImageModelProblem(imageModel) is { } unfit)
            {
                return Invalid(unfit);
            }

            if (speechModel is { Length: > 0 } && !IsOpenRouters(speechModel))
            {
                return Invalid($"A speech model must be one of OpenRouter's, such as {EnkiduConfig.BuiltInSpeechModel}.");
            }

            try
            {
                live.Save(defaultModel, cheapModel, reasoning, imageModel, speechModel, request.TidiesSpeech);
            }
            catch (InvalidDataException exception)
            {
                return Invalid(exception.Message);
            }

            logger.Information(
                "The default model is now {DefaultModel}, the one for small jobs {CheapModel}, for pictures {ImageModel}, for speech {SpeechModel}, tidied {TidiesSpeech}, reasoning {Reasoning}",
                live.Default, live.Cheap, live.Image, live.Speech, live.TidiesSpeech, live.Reasoning ?? "automatic");
            return TypedResults.Ok(Of(live));
        });
    }

    /// <summary>What is wrong with a model asked to make pictures, if anything. Only OpenRouter makes them.</summary>
    public static string? ImageModelProblem(string model) =>
        IsOpenRouters(model) ? null : $"An image model must be one of OpenRouter's, such as {EnkiduConfig.BuiltInImageModel}.";

    private static bool IsOpenRouters(string model) =>
        !model.Any(character => char.IsWhiteSpace(character) || char.IsControl(character))
        && ModelRouter.TrySplit(model, out var provider, out _) && provider == ProviderTable.OpenRouterName;

    /// <summary>The models that make pictures, none while no picture can be made.</summary>
    public static void MapImageModels(this WebApplication app, OpenRouterMedia media, LiveModels live, Func<bool> hasKey) =>
        app.MapGet(ApiV1.ImageModels, (CancellationToken cancellationToken) =>
            ListedAsync(hasKey, media.ImageModelsAsync, () => live.Image, "image", cancellationToken));

    /// <summary>The list of the models that do one of OpenRouter's jobs, which is empty while there is no key to ask it with.</summary>
    internal static async Task<IResult> ListedAsync(
        Func<bool> hasKey,
        Func<CancellationToken, Task<IReadOnlyList<(string Id, string Name)>>> list,
        Func<string> chosen,
        string job,
        CancellationToken cancellationToken)
    {
        if (!hasKey())
        {
            return TypedResults.Ok(new NamedModelList([], chosen()));
        }

        try
        {
            var models = await list(cancellationToken);
            return TypedResults.Ok(new NamedModelList([.. models.Select(model => new NamedModel(model.Id, model.Name))], chosen()));
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return ApiProblems.Result(
                StatusCodes.Status502BadGateway, ErrorCodes.ModelsUnavailable, $"OpenRouter's list of {job} models could not be had.");
        }
    }

    /// <summary>What is wrong with the model asked for, if anything. A catalog that cannot be reached checks nothing.</summary>
    public static async Task<string?> ProblemAsync(string model, ModelCatalog catalog, CancellationToken cancellationToken)
    {
        if (model.Any(character => char.IsWhiteSpace(character) || char.IsControl(character))
            || !ModelRouter.TrySplit(model, out var provider, out _))
        {
            return "model must be provider:model, such as openrouter:vendor/name.";
        }

        return (await catalog.FindAsync(model, cancellationToken)).Result switch
        {
            ModelLookup.NoTools => $"{model} cannot call tools, which Enkidu needs.",
            // A provider that needs a key lists nothing until one is stored.
            ModelLookup.Unknown when ProviderTable.Find(provider) is { KeyName: not null } keyed =>
                $"No model {model} is listed. GET {ApiV1.Models} lists them, once the key of {keyed.Display} is stored with \"enkidu providers add {keyed.Name}\".",
            ModelLookup.Unknown => $"No model {model} is listed. GET {ApiV1.Models} lists them.",
            _ => null,
        };
    }

    private static ModelSettings Of(LiveModels live) =>
        new(live.Default, live.Cheap, live.Reasoning, EnkiduConfig.BuiltInDefaultModel, live.Image, live.Speech, live.TidiesSpeech);

    private static IResult Invalid(string detail) =>
        ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, detail);
}
