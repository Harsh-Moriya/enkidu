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
}
