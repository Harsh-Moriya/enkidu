using Enkidu.Core.Accounts;
using Enkidu.Core.Agents;
using Enkidu.Core.CustomTools;
using Enkidu.Core.Extensions;
using Enkidu.Core.Knowledge;
using Enkidu.Core.Mcp;
using Enkidu.Core.Skills;
using Enkidu.Core.Spaces;
using Enkidu.Core.Storage;
using Enkidu.Core.Tasks;
using Enkidu.Core.Tools;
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
/// <param name="Change">The lines the repair takes out and puts in, to be seen before it is agreed to.</param>
public sealed record Repair(string Description, Action Apply, string? Change = null);

/// <param name="Place">The file or folder: a path inside the home folder, else a full path.</param>
public sealed record Finding(FindingLevel Level, string Place, string Problem, string Remedy, Repair? Repair = null);

/// <summary>Says what is wrong with an install, reading its files itself, so that a service that cannot start is not needed.</summary>
public static class Doctor
{
    /// <summary>What is wrong, broken things and warnings in the order the files were read. Changes nothing.</summary>
    public static IReadOnlyList<Finding> Examine(EnkiduPaths paths) =>
        Examine(paths, settings => Sandbox.Detect(settings, [paths.Home, paths.ConfigDirectory]));

    internal static IReadOnlyList<Finding> Examine(EnkiduPaths paths, Func<SandboxSettings, Sandbox> sandbox)
    {
        var findings = new List<Finding>();
        Check(findings, Place(paths, paths.ConfigFile), "Fix the file. Until then Enkidu does not start.", () => EnkiduConfig.Load(paths),
            repair: () => LastGood.For(paths, paths.ConfigFile));
        foreach (var file in PolicyFiles(paths))
        {
            Check(
                findings, Place(paths, file), "Fix the file. Until then the tools it covers cannot be used.", () => Policy.Listed(file),
                repair: () => LastGood.For(paths, file));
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
        Check(
            findings, paths.AccountsFile, "Connect your accounts again in the web app, which writes the file anew.",
            () =>
            {
                if (new AccountStore(paths).DamagedLine() is { } line)
                {
                    throw new InvalidDataException($"The file cannot be read at line {line}, so no account is signed in.");
                }
            });
        CheckDatabase(findings, paths);
        findings.AddRange(LeftOut(paths).Select(left =>
            new Finding(FindingLevel.Broken, left.Place, left.Reason, "Fix the file. Until then it is left out.")));
        CheckExtensions(findings, paths);
        CheckDefaults(findings, paths);
        CheckFolders(findings, paths);
        CheckSandbox(findings, paths, sandbox);
        CheckRules(findings, paths);
        return findings;
    }

    private static void CheckDatabase(List<Finding> findings, EnkiduPaths paths)
    {
        if (!File.Exists(paths.DatabaseFile))
        {
            return;
        }

        const string Restore = "Restore a backup with `enkidu restore <file.zip> --replace`.";
        var place = Place(paths, paths.DatabaseFile);
        var (version, damage) = Database.Inspect(paths.DatabaseFile);
        if (damage is not null)
        {
            findings.Add(new Finding(FindingLevel.Broken, place, $"The database cannot be read: {damage}", Restore));
        }
        else if (version > Database.SchemaVersion)
        {
            findings.Add(new Finding(
                FindingLevel.Broken, place,
                $"A newer version of Enkidu wrote it: its schema is {version}, and this one reads up to {Database.SchemaVersion}.",
                $"Update Enkidu. {Restore}"));
        }
    }

    // Read and not started, as what an extension does when it starts needs a running service.
    private static void CheckExtensions(List<Finding> findings, EnkiduPaths paths) =>
        findings.AddRange(ExtensionLibrary.Find(paths).Where(found => found.Problem is not null).Select(found => new Finding(
            FindingLevel.Broken, found.Folder, found.Problem!, "Put one built for this Enkidu in the folder, or remove the folder.")));

    private static void CheckDefaults(List<Finding> findings, EnkiduPaths paths) =>
        findings.AddRange(HomeBootstrap.Missing(paths).Select(file => new Finding(
            FindingLevel.Warning, Place(paths, file), "The file is not there.", "Enkidu makes it again when it next starts.",
            new Repair($"Make {Place(paths, file)} again", () => HomeBootstrap.Make(paths, file)))));

    private static void CheckFolders(List<Finding> findings, EnkiduPaths paths)
    {
        var named = SpaceLibrary.Scan(paths, writeIds: false).Spaces
            .Select(space => (Place: $"spaces/{space.Name}/{SpaceLibrary.FileName}", Folder: space.WorkingFolder))
            .Prepend((Place: Place(paths, paths.ConfigFile), Folder: Config(paths)?.ChatFolder));
        findings.AddRange(named
            .Where(setting => setting.Folder is not null && !Directory.Exists(setting.Folder))
            .Select(setting => new Finding(
                FindingLevel.Warning, setting.Place, $"The working folder {setting.Folder} is not there.", "Make the folder, or change the setting.")));
    }

    private static void CheckSandbox(List<Finding> findings, EnkiduPaths paths, Func<SandboxSettings, Sandbox> sandbox)
    {
        var settings = Config(paths)?.Sandbox ?? new SandboxSettings();
        var required = SpaceLibrary.Scan(paths, writeIds: false).Spaces
            .Where(space => space.Sandbox == SandboxMode.Required)
            .Select(space => $"spaces/{space.Name}/{SpaceLibrary.FileName}")
            .ToList();
        if (settings.Mode == SandboxMode.Required)
        {
            required.Insert(0, Place(paths, paths.ConfigFile));
        }

        // Looking for bwrap runs it, which is only worth doing when something depends on the answer.
        if (required.Count > 0 && sandbox(settings).Unavailable is { } reason)
        {
            findings.AddRange(required.Select(place => new Finding(
                FindingLevel.Broken, place, $"The sandbox is required, and programs cannot be confined here: {reason}",
                "Install what is missing, or set the sandbox to auto.")));
        }
    }

    // What a policy file lets be changed or run with nobody asked.
    private static void CheckRules(List<Finding> findings, EnkiduPaths paths)
    {
        foreach (var file in PolicyFiles(paths))
        {
            IReadOnlyDictionary<string, ToolRule> rules;
            try
            {
                rules = Policy.Listed(file);
            }
            // Reported already, as a file that cannot be used.
            catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                continue;
            }

            findings.AddRange(new[] { "shell", "edit_file", "write_file" }
                .Where(tool => rules.TryGetValue(tool, out var rule) && rule == ToolRule.Allow)
                .Select(tool => new Finding(
                    FindingLevel.Warning, Place(paths, file), $"{tool} is set to allow, so it runs without asking.",
                    "Set it to ask, unless that is what you want.")));
        }
    }

    // Null when the file cannot be used, which is reported by itself.
    private static EnkiduConfig? Config(EnkiduPaths paths)
    {
        try
        {
            return EnkiduConfig.Load(paths);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // What the libraries leave out, in their own words. The accounts are not asked for: their file is checked above.
    private static IEnumerable<(string Place, string Reason)> LeftOut(EnkiduPaths paths)
    {
        var spaces = SpaceLibrary.Scan(paths, writeIds: false);
        string?[] layers = [null, .. spaces.Spaces.Select(space => space.Name)];
        return spaces.Problems.Select(problem => (In("spaces", problem.Folder), problem.Reason))
            .Concat(AgentLibrary.ScanAll(paths, writeIds: false).Problems.Select(problem => (In("agents", problem.Folder), problem.Reason)))
            // A space is read with what is everywhere, whose problems would otherwise be told once for each.
            .Concat(layers.SelectMany(space => SkillLibrary.Scan(paths, space).Problems).Distinct()
                .Select(problem => (In("skills", problem.Folder), problem.Reason)))
            .Concat(TaskLibrary.ScanAll(paths, writeIds: false).Problems.Select(problem => ($"{In("tasks", problem.Name)}.md", problem.Reason)))
            // Which names are taken by built-in tools is known only to a running service.
            .Concat(CustomToolLibrary.ScanAll(paths, []).Problems.Select(problem => (In("tools", problem.Folder), problem.Reason)))
            .Concat(layers.SelectMany(space => KnowledgeLibrary.Scan(paths, space).Problems).Distinct()
                .Select(problem => (In("knowledge", problem.Path), problem.Reason)))
            .Concat(McpConfig.ScanAll(paths, ofAccounts: false).Problems.Select(problem => (problem.Source, problem.Reason)));
    }

    // The libraries name what is in a space as "space:name".
    private static string In(string kind, string name) =>
        name.Split(':', 2) is [var space, var own] ? $"spaces/{space}/{kind}/{own}" : $"{kind}/{name}";

    // Reads something as Enkidu does, and reports why it could not.
    private static void Check(
        List<Finding> findings, string place, string remedy, Action read, Func<InvalidDataException, string>? invalid = null,
        Func<Repair?>? repair = null)
    {
        try
        {
            read();
        }
        catch (InvalidDataException exception)
        {
            findings.Add(new Finding(FindingLevel.Broken, place, invalid?.Invoke(exception) ?? exception.Message, remedy, repair?.Invoke()));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            findings.Add(new Finding(FindingLevel.Broken, place, exception.Message, remedy));
        }
    }

    internal static string Place(EnkiduPaths paths, string file) => Path.GetRelativePath(paths.Home, file).Replace('\\', '/');

    // Found by their place rather than through the spaces and agents, whose own files may be what is broken.
    internal static IEnumerable<string> PolicyFiles(EnkiduPaths paths)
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
