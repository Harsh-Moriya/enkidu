using Enkidu.Core.Conversations;
using Enkidu.Core.Models;

namespace Enkidu.Core.Extensions;

/// <summary>What one extension is given: where it may keep things, the parts of the service it may use, and what it says to register.</summary>
public sealed class ExtensionHost
{
    private readonly List<(string Label, Func<string?> Value)> _lines = [];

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

    /// <summary>Adds a line shown with the extension, read each time it is shown; a null value leaves it out.</summary>
    public void AddLine(string label, Func<string?> value) => _lines.Add((label, value));

    /// <summary>What <c>settings.yaml</c> in the extension's folder holds; null when there is none.</summary>
    /// <exception cref="InvalidDataException">It is not valid YAML, or names something unknown or twice.</exception>
    public T? ReadSettings<T>()
        where T : class => YamlFile.Read<T>(Path.Combine(Folder, "settings.yaml"));
}
