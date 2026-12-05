namespace Enkidu.Core;

/// <summary>Reads files that another process may be writing, replacing or removing at the same moment.</summary>
internal static class SharedFile
{
    // Windows refuses a reader that does not share deletion while a rename still holds the file it put in place.
    public static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public static string ReadAllText(string path)
    {
        using var reader = new StreamReader(OpenRead(path));
        return reader.ReadToEnd();
    }
}
