using Enkidu.Cli;
using Enkidu.Client;
using Enkidu.Core;
using Enkidu.Core.Backup;
using Enkidu.Core.Diagnosis;
using Enkidu.Core.Mcp;
using Enkidu.Core.Storage;
using Enkidu.Core.Tools;

namespace Enkidu;

/// <summary>Reads for the CLI what only Core knows how to read.</summary>
internal static class LocalInstallation
{
    public static Installation Resolve(Func<string, string?> environment)
    {
        var paths = EnkiduPaths.Resolve(environment);
        return new Installation(
            () => ReadEndpoint(paths, environment),
            // Full paths: the service starts in another folder, where relative overrides would point elsewhere.
            new Dictionary<string, string>
            {
                [EnkiduPaths.HomeVariable] = paths.Home,
                [EnkiduPaths.ConfigDirectoryVariable] = paths.ConfigDirectory,
            },
            paths.LogDirectory,
            Restore: request =>
            {
                var restored = HomeBackup.Restore(
                    paths, request.Archive, request.Replace, TimeProvider.System, code: request.Code, replaceUnused: request.IfUnused);
                return new RestoreOutcome(
                    paths.Home, restored.Files, restored.Manifest.Version, restored.Manifest.CreatedAt, restored.SetAside,
                    restored.FromAnotherSystem, restored.Missing, restored.Keys);
            },
            Home: paths.RealHome,
            Examine: () => Examine(paths),
            BrowserOn: OperatingSystem.IsLinux() ? () => TurnBrowserOn(paths) : null,
            Moving: new Moving(
                () => MovedNote.Refusal(paths), () => MovedNote.Leave(paths, TimeProvider.System), () => MovedNote.Remove(paths),
                path => WriteMoveFile(paths, path)));
    }

    private static IReadOnlyList<DoctorFinding> Examine(EnkiduPaths paths) =>
    [
        .. Doctor.Examine(paths).Select(finding => new DoctorFinding(
            finding.Level == FindingLevel.Broken, finding.Place, finding.Problem, finding.Remedy,
            finding.Repair is { } repair ? new DoctorRepair(repair.Description, repair.Change, repair.Apply) : null)),
    ];

    private static string WriteMoveFile(EnkiduPaths paths, string path)
    {
        HomeBootstrap.Run(paths);
        using var held = ServiceLock.TryAcquire(paths)
            ?? throw new IOException($"A service is still using {paths.Home}, so nothing was written. Run `enkidu stop` and try again.");
        using var database = new Database(paths.DatabaseFile);
        database.Migrate();
        var code = MoveCode.New();
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using var file = new FileStream(path, options);
        HomeBackup.Write(file, paths, database, TimeProvider.System, CancellationToken.None, code: code);
        return code;
    }

    private static BrowserOutcome TurnBrowserOn(EnkiduPaths paths)
    {
        var settings = EnkiduConfig.Load(paths).Sandbox ?? new SandboxSettings();
        var sandbox = Sandbox.Detect(settings, []);
        var added = BrowserServer.TurnOn(paths, confined: sandbox.Unavailable is null && settings.Mode != SandboxMode.Off);
        var installed = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(folder => File.Exists(Path.Combine(folder, BrowserServer.Program)));
        return new BrowserOutcome(added.Server, added.Rules, installed);
    }

    private static ServiceEndpoint ReadEndpoint(EnkiduPaths paths, Func<string, string?> environment)
    {
        var port = EnkiduConfig.Load(paths).ServicePort;
        var token = new Secrets(paths, environment).Find(Secrets.ApiTokenName);
        // A running service is reached where it says it is, which the settings may no longer name.
        return ServiceRecord.FindRunning(paths) is { } running
            ? new ServiceEndpoint(running.Address, token)
            {
                ProcessId = running.ProcessId,
                PendingPort = running.Address.Port == port ? null : port,
            }
            : new ServiceEndpoint(new Uri($"http://127.0.0.1:{port}"), token);
    }
}
