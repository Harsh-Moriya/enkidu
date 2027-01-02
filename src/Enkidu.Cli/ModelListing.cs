using System.Globalization;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>How models are shown in a terminal, and how what a person types is turned back into one.</summary>
internal static class ModelListing
{
    private const int Suggested = 5;

    private const int MostListed = 1000;

    /// <summary>What can follow <c>--reasoning</c> and <c>/model</c>: the levels, and <c>default</c> for the model's own.</summary>
    public const string DefaultWord = "default";

    public static readonly IReadOnlyList<string> LevelWords = [.. ReasoningLevels.All, DefaultWord];

    /// <summary>One line per model: id, context, prices per million tokens, the reasoning it allows and whether it takes images.</summary>
    public static IEnumerable<string> Lines(IEnumerable<ModelInfo> models, string defaultModel, string? current = null) =>
        models.Select(model =>
            $"{model.Id}  {Context(model.ContextLength)}  {Prices(model)}  {Reasoning(model.Reasoning)}"
            + (model.Id == defaultModel ? "  [default]" : "")
            + (model.Id == current ? "  [this chat]" : "")
            + (model.AcceptsImages ? "  [images]" : "")
            // OpenRouter's are the only ones listed without a key, so another that cannot be used is an extension's.
            + (model.Available ? "" : model.Provider == "openrouter" ? "  [no key]" : "  [not available]"));

    /// <summary>The model a person means by its whole id, or by its id without the provider when one provider has it.</summary>
    /// <exception cref="ServiceException">There is no such model, or the text fits several.</exception>
    public static async Task<ModelInfo> FindAsync(ServiceClient service, string text, CancellationToken cancellationToken)
    {
        text = text.Trim();
        var all = (await service.ListModelsAsync(query: null, MostListed, cancellationToken)).Items;
        if (Exact(all, text) is { } found)
        {
            return found;
        }

        var close = (await service.ListModelsAsync(text, Suggested, cancellationToken)).Items;
        throw new ServiceException(
            close.Count == 0
                ? $"There is no model \"{text}\". \"enkidu models\" lists them."
                : $"There is no model \"{text}\". Did you mean {string.Join(", ", close.Select(model => model.Id))}?");
    }

    /// <summary>The model that every word is somewhere in the id or name of, as the service's own search finds them.</summary>
    public static IReadOnlyList<ModelInfo> Matching(IEnumerable<ModelInfo> models, string words)
    {
        var wanted = words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return [.. models.Where(model => wanted.All(word =>
            model.Id.Contains(word, StringComparison.OrdinalIgnoreCase) || model.Name.Contains(word, StringComparison.OrdinalIgnoreCase)))];
    }

    /// <summary>The model named by its whole id, or by its id without the provider when only one provider has it; else null.</summary>
    /// <exception cref="ServiceException">The provider is left out and more than one provider has the model.</exception>
    public static ModelInfo? Exact(IReadOnlyList<ModelInfo> models, string text)
    {
        text = text.Trim();
        if (models.Where(model => string.Equals(model.Id, text, StringComparison.OrdinalIgnoreCase)).ToArray() is [var whole])
        {
            return whole;
        }

        var bare = models.Where(model => model.Id.EndsWith(":" + text, StringComparison.OrdinalIgnoreCase)).ToArray();
        return bare.Length > 1
            ? throw new ServiceException($"{text} is served by more than one provider. Give the whole id, such as {bare[0].Id}.")
            : bare.SingleOrDefault();
    }

    /// <summary>Splits a trailing reasoning word from what comes before it.</summary>
    public static (string Words, string? Level) SplitLevel(string text)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Length > 0 && LevelWords.Contains(words[^1], StringComparer.OrdinalIgnoreCase)
            ? (string.Join(' ', words[..^1]), words[^1].ToLowerInvariant())
            : (string.Join(' ', words), null);
    }

    /// <summary>The level as the service takes it: the empty text is the model's own default.</summary>
    public static string ForService(string level) => level == DefaultWord ? "" : level;

    public static string Context(int? tokens) => tokens switch
    {
        null => "-",
        >= 1_000_000 => $"{tokens / 1_000_000.0:0.#}M",
        >= 1_000 => $"{tokens / 1_000}K",
        _ => tokens.ToString()!,
    };

    private static string Prices(ModelInfo model) =>
        $"{Price(model.PromptPrice)}/{Price(model.CompletionPrice)}";

    private static string Price(decimal? perMillion) =>
        perMillion is { } price ? "$" + price.ToString("0.####", CultureInfo.InvariantCulture) : "-";

    private static string Reasoning(ReasoningSupport support) => support switch
    {
        { Levels.Count: 0, Mandatory: true } => "reasons always",
        { Levels.Count: 0 } => "reasoning: model's own",
        _ => $"reasoning: {string.Join(',', support.Levels)}" + (support.Mandatory ? " (always on)" : ""),
    };
}
