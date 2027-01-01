using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Enkidu.Core;

/// <summary>Reads and replaces files that another process may be using at the same moment.</summary>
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

    /// <summary>
    /// Puts <paramref name="source"/> in the place of <paramref name="target"/> in one step, while readers that use
    /// <see cref="OpenRead"/> have the target open. They go on with the file as it was.
    /// </summary>
    public static void Replace(string source, string target)
    {
        // Windows refuses a plain move over a file that is open, however it is shared. Not every file system can do
        // the rename that is allowed, and the move then does what it can or says what is wrong.
        if (!OperatingSystem.IsWindows() || !TryRenameOver(source, target))
        {
            File.Move(source, target, overwrite: true);
        }
    }

    // FILE_RENAME_INFO with POSIX semantics, which leaves an open target to whoever has it and gives the name away at once.
    private static bool TryRenameOver(string source, string target)
    {
        const uint DeleteAccess = 0x00010000, ShareAll = 7, OpenExisting = 3;
        const int FileRenameInfoEx = 22;
        const byte ReplaceIfExists = 1, PosixSemantics = 2;

        using var file = CreateFile(source, DeleteAccess, ShareAll, 0, OpenExisting, 0, 0);
        if (file.IsInvalid)
        {
            return false;
        }

        // The flags, a handle that stays empty, the length of the name in bytes and the name.
        var name = Encoding.Unicode.GetBytes(Path.GetFullPath(target));
        var lengthAt = 2 * nint.Size;
        var information = new byte[lengthAt + sizeof(int) + name.Length + sizeof(char)];
        information[0] = ReplaceIfExists | PosixSemantics;
        BinaryPrimitives.WriteInt32LittleEndian(information.AsSpan(lengthAt), name.Length);
        name.CopyTo(information, lengthAt + sizeof(int));
        return SetFileInformationByHandle(file, FileRenameInfoEx, information, information.Length);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(
        string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, byte[] information, int size);
}
