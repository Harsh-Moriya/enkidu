namespace Enkidu.Core;

/// <summary>Lets only one service use a home folder at a time. The operating system releases it if the process dies.</summary>
public static class ServiceLock
{
    /// <summary>Takes the lock, or returns null when another holder has it. Disposing the result releases it.</summary>
    public static IDisposable? TryAcquire(EnkiduPaths paths)
    {
        OwnerOnlyDirectory.Create(paths.StateDirectory);
        try
        {
            return new FileStream(paths.LockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException) when (File.Exists(paths.LockFile))
        {
            return null;
        }
    }
}
