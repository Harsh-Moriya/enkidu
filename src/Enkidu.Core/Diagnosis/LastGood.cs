using System.Globalization;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Diagnosis;

/// <summary>
/// Copies of the config and policy files as they last read, kept under <c>state/last-good</c>, and the repair of one
/// that no longer reads.
/// </summary>
public static class LastGood
{
    /// <summary>Copies each config and policy file that reads. One that does not leaves the copy there was.</summary>
    public static void Keep(EnkiduPaths paths)
    {
        var copies = Copies(paths);
        foreach (var file in Doctor.PolicyFiles(paths).Prepend(paths.ConfigFile))
        {
            try
            {
                if (File.Exists(file) && Reads(paths, file))
                {
                    OwnerOnlyFile.Write(CopyOf(paths, copies, file), SharedFile.ReadAllText(file));
                }
            }
            // A spare copy is never worth failing a start or a save for.
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>
    /// How a config or policy file that does not read can be put right; null where nothing may take its place, which
    /// is a space's or an agent's policy with no copy: without the file its rules would be gone.
    /// </summary>
    internal static Repair? For(EnkiduPaths paths, string file)
    {
        var copies = Copies(paths);
        var copy = CopyOf(paths, copies, file);
        var kept = File.Exists(copy);
        var usable = kept && Reads(copies, copy);
        if ((usable ? SharedFile.ReadAllText(copy) : HomeBootstrap.Default(paths, file)) is not { } content)
        {
            return null;
        }

        var place = Doctor.Place(paths, file);
        var description = usable ? $"Put back the copy of {place} that last worked"
            : kept ? $"Put the default {place} in its place, as the copy that last worked cannot be read by this version"
            : $"Put the default {place} in its place, as there is no copy that worked";
        return new Repair(description, () => Replace(file, content), Diff.Whole(SharedFile.ReadAllText(file), content));
    }

    // The broken file is copied first and never taken away: a policy that is gone is looser than one that is broken.
    private static void Replace(string file, string content)
    {
        File.Copy(file, $"{file}.broken-{DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}");
        OwnerOnlyFile.Write(file, content);
    }

    // The same paths with the copies' folder for a home, so that a copy is found and read as its file is.
    private static EnkiduPaths Copies(EnkiduPaths paths) => paths with { Home = Path.Combine(paths.StateDirectory, "last-good") };

    private static string CopyOf(EnkiduPaths paths, EnkiduPaths copies, string file) =>
        Path.Combine(copies.Home, Path.GetRelativePath(paths.Home, file));

    private static bool Reads(EnkiduPaths paths, string file)
    {
        try
        {
            if (file == paths.ConfigFile)
            {
                EnkiduConfig.Load(paths);
            }
            else
            {
                Policy.Listed(file);
            }

            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }
}
