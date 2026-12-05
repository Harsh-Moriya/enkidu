namespace Enkidu.Core;

internal static class OwnerOnlyDirectory
{
    /// <summary>Creates missing directories so only the owner can enter them. Windows relies on the inherited ACL.</summary>
    public static void Create(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
