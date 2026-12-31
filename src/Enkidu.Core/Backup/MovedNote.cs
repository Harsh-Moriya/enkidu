namespace Enkidu.Core.Backup;

/// <summary>
/// The note <c>enkidu move</c> leaves in the config folder. While it is there no service starts, so that two computers
/// never answer Telegram and run tasks from the same data.
/// </summary>
public static class MovedNote
{
    /// <summary>Why this Enkidu does not start, in words for its owner; null when it was not moved.</summary>
    public static string? Refusal(EnkiduPaths paths) =>
        File.Exists(paths.MovedFile)
            ? $"This Enkidu was moved to another computer on {File.ReadAllText(paths.MovedFile).Trim()}, so it does not start here: two would "
              + "both answer Telegram and run tasks. `enkidu move --cancel` lets it start again."
            : null;

    public static void Leave(EnkiduPaths paths, TimeProvider time) =>
        OwnerOnlyFile.Write(paths.MovedFile, $"{time.GetUtcNow():yyyy-MM-dd}\n");

    public static void Remove(EnkiduPaths paths)
    {
        if (File.Exists(paths.MovedFile))
        {
            File.Delete(paths.MovedFile);
        }
    }
}
