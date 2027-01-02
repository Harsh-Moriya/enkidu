namespace Enkidu.Core.Tests;

/// <summary>Puts the test extension in a home's extensions folder, as a user would put one there.</summary>
internal static class InstalledExtension
{
    public static string Put(EnkiduPaths paths, string name)
    {
        var folder = Path.Combine(paths.ExtensionsDirectory, name);
        Directory.CreateDirectory(folder);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Enkidu.TestExtension.dll"), Path.Combine(folder, $"{name}.dll"));
        return folder;
    }

    /// <summary>Puts one that provides models under the given name.</summary>
    public static string Providing(EnkiduPaths paths, string name, string provider) => Put(paths, name, $"provider: {provider}\n");

    /// <summary>Puts one that does the tasks that name the given runner.</summary>
    public static string Running(EnkiduPaths paths, string name, string runner) => Put(paths, name, $"runner: {runner}\n");

    private static string Put(EnkiduPaths paths, string name, string settings)
    {
        var folder = Put(paths, name);
        File.WriteAllText(Path.Combine(folder, "settings.yaml"), settings);
        return folder;
    }
}
