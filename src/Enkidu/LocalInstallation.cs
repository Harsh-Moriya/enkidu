using Enkidu.Cli;
using Enkidu.Core;

namespace Enkidu;

/// <summary>Reads for the CLI what only Core knows how to read.</summary>
internal static class LocalInstallation
{
    public static Installation Resolve(Func<string, string?> environment)
    {
        var paths = EnkiduPaths.Resolve(environment);
        return new Installation(
            () => new ServiceEndpoint(
                new Uri($"http://127.0.0.1:{EnkiduConfig.Load(paths).ServicePort}"),
                new Secrets(paths, environment).Find(Secrets.ApiTokenName)),
            // Full paths: the service starts in another folder, where relative overrides would point elsewhere.
            new Dictionary<string, string>
            {
                [EnkiduPaths.HomeVariable] = paths.Home,
                [EnkiduPaths.ConfigDirectoryVariable] = paths.ConfigDirectory,
            },
            paths.LogDirectory);
    }
}
