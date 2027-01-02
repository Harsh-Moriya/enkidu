using Enkidu.Core.Accounts;
using YamlDotNet.Core;

namespace Enkidu.Core.Diagnosis;

public enum FindingLevel
{
    /// <summary>Something does not work until this is put right.</summary>
    Broken,

    /// <summary>It works, but is probably not what the user meant.</summary>
    Warning,
}

/// <param name="Description">What will be done, in the words of the question that asks for it.</param>
public sealed record Repair(string Description, Action Apply);

/// <param name="Place">The file or folder: a path inside the home folder, else a full path.</param>
public sealed record Finding(FindingLevel Level, string Place, string Problem, string Remedy, Repair? Repair = null);

/// <summary>Says what is wrong with an install, reading its files itself, so that a service that cannot start is not needed.</summary>
public static class Doctor
{
    /// <summary>What is wrong, broken things and warnings in the order the files were read. Changes nothing.</summary>
    public static IReadOnlyList<Finding> Examine(EnkiduPaths paths)
    {
        var findings = new List<Finding>();
        Check(findings, Place(paths, paths.ConfigFile), "Fix the file. Until then Enkidu does not start.", () => EnkiduConfig.Load(paths));
        foreach (var file in PolicyFiles(paths))
        {
            Check(findings, Place(paths, file), "Fix the file. Until then the tools it covers cannot be used.", () => Policy.Listed(file));
        }

        Check(
            findings, paths.SecretsFile, "Make the file readable by the user Enkidu runs as.",
            () => new Secrets(paths, _ => null).FromFile(Secrets.ApiTokenName));

        // The three files that hold secrets are reported by line only: what a parser says of a line can quote it.
        Check(
            findings, paths.VaultFile, "Fix the file, or move it elsewhere and add the sign-ins again with `enkidu vault add`.",
            () => new Vault(paths).Entries(),
            exception => exception.InnerException is YamlException yaml
                ? $"The file cannot be read at line {yaml.Start.Line}."
                : "An entry lacks its site, username or password.");
        if (new AccountStore(paths).DamagedLine() is { } line)
        {
            findings.Add(new Finding(
                FindingLevel.Broken, paths.AccountsFile, $"The file cannot be read at line {line}, so no account is signed in.",
                "Connect your accounts again in the web app, which writes the file anew."));
        }

        return findings;
    }

    // Reads something as Enkidu does, and reports why it could not.
    private static void Check(
        List<Finding> findings, string place, string remedy, Action read, Func<InvalidDataException, string>? invalid = null)
    {
        try
        {
            read();
        }
        catch (InvalidDataException exception)
        {
            findings.Add(new Finding(FindingLevel.Broken, place, invalid?.Invoke(exception) ?? exception.Message, remedy));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            findings.Add(new Finding(FindingLevel.Broken, place, exception.Message, remedy));
        }
    }

    private static string Place(EnkiduPaths paths, string file) => Path.GetRelativePath(paths.Home, file).Replace('\\', '/');

    // Found by their place rather than through the spaces and agents, whose own files may be what is broken.
    private static IEnumerable<string> PolicyFiles(EnkiduPaths paths)
    {
        var spaces = Folders(paths.SpacesDirectory).Select(folder => Path.GetFileName(folder)).ToList();
        return spaces.Select(paths.SpacePolicyFile)
            .Concat(spaces.Prepend(null).SelectMany(space =>
                Folders(paths.AgentsDirectoryOf(space)).Select(folder => paths.AgentPolicyFile(Path.GetFileName(folder), space))))
            .Prepend(paths.PolicyFile)
            .Where(File.Exists);
    }

    private static IEnumerable<string> Folders(string directory) =>
        Directory.Exists(directory) ? Directory.EnumerateDirectories(directory).Order(StringComparer.Ordinal) : [];
}
