using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Tasks;

namespace Enkidu.Core.Extensions;

/// <summary>The extensions of a running service, each with what it registered.</summary>
public sealed class ExtensionSet
{
    private readonly List<(FoundExtension Found, string? Problem, ExtensionHost? Host)> _extensions = [];
    private readonly Dictionary<string, ExtensionProvider> _providers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ITaskRunner> _runners = new(StringComparer.Ordinal);

    /// <summary>The models the extensions provide, by provider name.</summary>
    public IReadOnlyDictionary<string, ExtensionProvider> Providers => _providers;

    /// <summary>The runners the extensions provide, by name.</summary>
    public IReadOnlyDictionary<string, ITaskRunner> Runners => _runners;

    /// <summary>Makes each one found and has it register. One that fails is left out, with the reason, and the others load.</summary>
    /// <param name="hostFor">Gives the host an extension is to register with.</param>
    public static ExtensionSet Load(IReadOnlyList<FoundExtension> found, Func<FoundExtension, ExtensionHost> hostFor)
    {
        var set = new ExtensionSet();
        foreach (var extension in found)
        {
            if (extension.Create is null)
            {
                set._extensions.Add((extension, extension.Problem, null));
                continue;
            }

            var host = hostFor(extension);
            try
            {
                extension.Create().Register(host);
                var taken = set.Take(host);
                set._extensions.Add((extension, taken, taken is null ? host : null));
            }
            // It is code that Enkidu does not know, and nothing it does may stop the service from starting.
            catch (Exception exception)
            {
                var said = exception is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner : exception;
                set._extensions.Add((extension, $"It could not start: {said.Message}", null));
            }
        }

        return set;
    }

    // Takes all that an extension provides, or none of it and says which name is taken already.
    private string? Take(ExtensionHost host)
    {
        var providers = new Dictionary<string, ExtensionProvider>(StringComparer.Ordinal);
        foreach (var provider in host.Providers)
        {
            if (ProviderTable.Find(provider.Name) is not null || _providers.ContainsKey(provider.Name) || !providers.TryAdd(provider.Name, provider))
            {
                return $"It provides the models \"{provider.Name}\", which are provided already.";
            }
        }

        var runners = new Dictionary<string, ITaskRunner>(StringComparer.Ordinal);
        foreach (var runner in host.Runners)
        {
            if (_runners.ContainsKey(runner.Name) || !runners.TryAdd(runner.Name, runner))
            {
                return $"It runs tasks as \"{runner.Name}\", which is taken already.";
            }
        }

        foreach (var (name, provider) in providers)
        {
            _providers.Add(name, provider);
        }

        foreach (var (name, runner) in runners)
        {
            _runners.Add(name, runner);
        }

        return null;
    }

    public IReadOnlyList<ExtensionInfo> Describe() =>
    [
        .. _extensions.Select(extension => new ExtensionInfo(
            extension.Found.Name,
            extension.Found.Version,
            extension.Problem,
            [.. (extension.Host?.Lines ?? []).Select(line => (line.Label, Value: Read(line.Value)))
                .Where(line => line.Value is not null)
                .Select(line => new ExtensionLine(line.Label, line.Value!))])),
    ];

    private static string? Read(Func<string?> line)
    {
        try
        {
            return line();
        }
        // The extension's own code, which the service reads as it starts: it is not trusted to return.
        catch (Exception exception)
        {
            return $"Could not be read: {exception.Message}";
        }
    }
}
