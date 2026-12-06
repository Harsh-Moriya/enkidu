using Enkidu.Contracts;
using Enkidu.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Enkidu.Service;

internal static class ModelEndpoints
{
    private const int LongestList = 1000;

    public static void MapModels(this WebApplication app, ModelCatalog catalog, string defaultModel) =>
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
            return TypedResults.Ok(new ModelList([.. found.Take(limit ?? LongestList)], defaultModel));
        });
}
