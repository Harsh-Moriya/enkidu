using Enkidu.Contracts;

namespace Enkidu.Core.Models;

/// <summary>The Claude models Enkidu offers: the CLI's own aliases, and any the user adds.</summary>
public static class ClaudeCatalog
{
    private static readonly string[] Aliases = ["opus", "sonnet", "haiku"];

    // The CLI neither lists context windows nor says which of its options a model takes, so none are claimed.
    public static Task<IReadOnlyList<CatalogEntry>> FetchAsync(IReadOnlyList<string> added, CancellationToken cancellationToken)
    {
        IReadOnlyList<CatalogEntry> entries =
        [
            .. Aliases.Concat(added).Distinct(StringComparer.Ordinal).Select(name => new CatalogEntry(
                new ModelInfo(
                    $"{ClaudeCodeModel.ProviderName}:{name}",
                    ClaudeCodeModel.ProviderName,
                    name,
                    ContextLength: null,
                    PromptPrice: null,
                    CompletionPrice: null,
                    new ReasoningSupport(Mandatory: false, [], null),
                    Available: false,
                    AcceptsImages: true),
                SupportsTools: true)),
        ];
        return Task.FromResult(entries);
    }
}
