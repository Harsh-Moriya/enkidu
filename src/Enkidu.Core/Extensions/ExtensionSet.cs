using Enkidu.Contracts;

namespace Enkidu.Core.Extensions;

/// <summary>The extensions of a running service, each with what it registered.</summary>
public sealed class ExtensionSet
{
    private readonly List<(FoundExtension Found, string? Problem, ExtensionHost? Host)> _extensions = [];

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
                set._extensions.Add((extension, null, host));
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
