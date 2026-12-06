using Enkidu.Contracts;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tests;

/// <summary>Models for tests that need a catalog, which no provider is asked for.</summary>
internal static class CatalogModels
{
    public const string Plain = "openrouter:test/plain";

    public const string Thinker = "openrouter:test/thinker";

    public const string Silent = "openrouter:test/silent";

    public const string NoTools = "openrouter:test/no-tools";

    public const string Vision = "openrouter:test/vision";

    public static CatalogEntry Entry(
        string id,
        string[]? levels = null,
        bool mandatory = false,
        string? defaultLevel = null,
        bool tools = true,
        int? context = 100_000,
        decimal? promptPrice = 1m,
        decimal? completionPrice = 2m,
        bool images = false) =>
        new(
            new ModelInfo(
                id,
                id[..id.IndexOf(':', StringComparison.Ordinal)],
                $"Name of {id}",
                context,
                promptPrice,
                completionPrice,
                new ReasoningSupport(mandatory, levels ?? [], defaultLevel),
                Available: false,
                AcceptsImages: images),
            tools);

    /// <summary>OpenRouter's models, as the given entries say.</summary>
    public static ModelCatalog Of(params CatalogEntry[] entries) => new(
        new Dictionary<string, Func<CancellationToken, Task<IReadOnlyList<CatalogEntry>>>>
        {
            ["openrouter"] = _ => Task.FromResult<IReadOnlyList<CatalogEntry>>(entries),
        },
        _ => true,
        TimeProvider.System,
        (_, _) => { });

    /// <summary>The built-in default, one that may reason at several levels, one that always does, one that says nothing of it, and one that cannot call tools.</summary>
    public static ModelCatalog Standard() => Of(StandardEntries());

    /// <summary>The standard models and one that takes images.</summary>
    public static ModelCatalog WithVision() => Of([.. StandardEntries(), Entry(Vision, images: true)]);

    private static CatalogEntry[] StandardEntries() =>
    [
        Entry(EnkiduConfig.BuiltInDefaultModel, [ReasoningLevels.Off, ReasoningLevels.Low, ReasoningLevels.High], defaultLevel: ReasoningLevels.High),
        Entry(Plain, [ReasoningLevels.Off, ReasoningLevels.Low, ReasoningLevels.High]),
        Entry(Thinker, [ReasoningLevels.Low, ReasoningLevels.High], mandatory: true, defaultLevel: ReasoningLevels.High),
        Entry(Silent),
        Entry(NoTools, tools: false),
    ];
}
