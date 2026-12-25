namespace Enkidu.Core;

/// <summary>Writes a file that only its owner may read, such as one holding secrets.</summary>
internal static class OwnerOnlyFile
{
    public static void Write(string path, string content)
    {
        OwnerOnlyDirectory.Create(Path.GetDirectoryName(path)!);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            // Set at creation, so what is written is never readable by others, even briefly.
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        // Written beside the target and moved over it, so a reader never sees a partial file.
        var temporary = path + ".tmp";
        File.Delete(temporary);
        using (var writer = new StreamWriter(temporary, options))
        {
            writer.Write(content);
        }

        try
        {
            File.Move(temporary, path, overwrite: true);
        }
        // A copy of the secrets is not left lying beside the file because something held it open.
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }
}
