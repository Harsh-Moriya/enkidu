using Enkidu.Cli;
using Enkidu.Client;
using Enkidu.Core;
using Enkidu.Core.Backup;
using Enkidu.Core.Mcp;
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
            Restore: (archive, replace) =>
            {
                var restored = HomeBackup.Restore(paths, archive, replace, TimeProvider.System);
                return new RestoreOutcome(
                    paths.Home, restored.Files, restored.Manifest.Version, restored.Manifest.CreatedAt, restored.SetAside,
                    restored.FromAnotherSystem, restored.Missing);
            },
            Home: paths.RealHome,
            BrowserOn: OperatingSystem.IsLinux() ? () => TurnBrowserOn(paths) : null);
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
