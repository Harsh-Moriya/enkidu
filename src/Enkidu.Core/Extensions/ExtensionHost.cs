using Enkidu.Core.Conversations;
using Enkidu.Core.Models;
using Enkidu.Core.Tasks;

namespace Enkidu.Core.Extensions;

/// <summary>Models an extension provides.</summary>
/// <param name="Name">The part of a model id before the colon.</param>
/// <param name="Model">Answers with one of the models, named by the part after the colon.</param>
/// <param name="Catalog">Lists them.</param>
/// <param name="Available">Whether they can be used now.</param>
/// <param name="KnowsPrice">Whether what a call costs is known, without which a limit on spending cannot be kept.</param>
public sealed record ExtensionProvider(
    string Name, IChatModel Model, Func<CancellationToken, Task<IReadOnlyList<CatalogEntry>>> Catalog, Func<bool> Available, bool KnowsPrice);

/// <summary>What one extension is given: where it may keep things, the parts of the service it may use, and what it says to register.</summary>
public sealed class ExtensionHost
{
    private readonly List<(string Label, Func<string?> Value)> _lines = [];
    private readonly List<ExtensionProvider> _providers = [];
    private readonly List<ITaskRunner> _runners = [];

    public required EnkiduPaths Paths { get; init; }

    /// <summary>The extension's own folder, which holds its library and its settings.</summary>
    public required string Folder { get; init; }

    /// <summary>Where it may keep files of its own, which a backup leaves out. Not made until the extension makes it.</summary>
    public required string StateFolder { get; init; }

    public required Func<string, string?> Environment { get; init; }

    public required Secrets Secrets { get; init; }

    public required ConversationStore Conversations { get; init; }

    public required ApprovalBroker Approvals { get; init; }

    public required UsageLog Usage { get; init; }

    /// <summary>Where tools are offered to a program, under a token made for one use.</summary>
    public required ToolSchemas Tools { get; init; }

    /// <summary>The address of the service's API, known once it is listening.</summary>
    public required Func<Uri> Address { get; init; }

    internal IReadOnlyList<(string Label, Func<string?> Value)> Lines => _lines;

    internal IReadOnlyList<ExtensionProvider> Providers => _providers;

    internal IReadOnlyList<ITaskRunner> Runners => _runners;

    public void AddProvider(ExtensionProvider provider) => _providers.Add(provider);

    public void AddRunner(ITaskRunner runner) => _runners.Add(runner);

    /// <summary>Adds a line shown with the extension, read each time it is shown; a null value leaves it out.</summary>
    public void AddLine(string label, Func<string?> value) => _lines.Add((label, value));

    /// <summary>What <c>settings.yaml</c> in the extension's folder holds; null when there is none.</summary>
    /// <exception cref="InvalidDataException">It is not valid YAML, or names something unknown or twice.</exception>
    public T? ReadSettings<T>()
        where T : class => YamlFile.Read<T>(Path.Combine(Folder, "settings.yaml"));
}
