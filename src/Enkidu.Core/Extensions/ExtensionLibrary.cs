using System.Reflection;
using System.Runtime.Loader;
using System.Text.RegularExpressions;

namespace Enkidu.Core.Extensions;

/// <param name="Name">The name of its folder.</param>
/// <param name="Version">The Enkidu version it was built for; null when that could not be read.</param>
/// <param name="Problem">Why it cannot be used; null when it can.</param>
/// <param name="Create">Makes the extension; null when there is a problem.</param>
public sealed record FoundExtension(string Name, string Folder, string? Version, string? Problem, Func<IEnkiduExtension>? Create);

/// <summary>
/// The extensions in the config folder, <c>extensions/&lt;name&gt;/&lt;name&gt;.dll</c>. A library is read into memory, so that
/// its file can be replaced or removed while it is in use.
/// </summary>
public static partial class ExtensionLibrary
{
    public static IReadOnlyList<FoundExtension> Find(EnkiduPaths paths) => Find(paths, typeof(ExtensionLibrary).Assembly.GetName().Version!);

    internal static IReadOnlyList<FoundExtension> Find(EnkiduPaths paths, Version running) =>
        Directory.Exists(paths.ExtensionsDirectory)
            ? [.. Directory.EnumerateDirectories(paths.ExtensionsDirectory).Order(StringComparer.Ordinal).Select(folder => Read(folder, running))]
            : [];

    private static FoundExtension Read(string folder, Version running)
    {
        var name = Path.GetFileName(folder);
        FoundExtension Refused(string problem, string? version = null) => new(name, folder, version, problem, null);
        if (!Names().IsMatch(name))
        {
            return Refused("The folder's name must be lowercase letters, digits and hyphens.");
        }

        var library = Path.Combine(folder, $"{name}.dll");
        if (!File.Exists(library))
        {
            return Refused($"There is no {name}.dll in the folder.");
        }

        string? version = null;
        try
        {
            // One context for each, so that two libraries of one name do not stand in each other's way. What they
            // refer to, Enkidu's own parts among it, is found where the program's is.
            var assembly = new AssemblyLoadContext($"extension {name}").LoadFromStream(new MemoryStream(File.ReadAllBytes(library)));
            var built = assembly.GetReferencedAssemblies()
                .FirstOrDefault(referred => referred.Name == typeof(ExtensionLibrary).Assembly.GetName().Name)?.Version;
            if (built is null)
            {
                return Refused("It has no extension in it.");
            }

            version = built.ToString(3);
            // Checked before its types are read, which one built against other parts may not survive.
            if (built != running)
            {
                return Refused($"It was built for Enkidu {version}, and this is {running.ToString(3)}. Build it again for this version.", version);
            }

            var type = assembly.GetExportedTypes()
                .FirstOrDefault(type => !type.IsAbstract && type.IsAssignableTo(typeof(IEnkiduExtension)));
            return type is null
                ? Refused("It has no extension in it.", version)
                : new(name, folder, version, null, () => (IEnkiduExtension)Activator.CreateInstance(type)!);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BadImageFormatException
            or TypeLoadException or ReflectionTypeLoadException)
        {
            return Refused($"It could not be loaded: {exception.Message}", version);
        }
    }

    [GeneratedRegex("^[a-z][a-z0-9-]{0,63}$")]
    private static partial Regex Names();
}
