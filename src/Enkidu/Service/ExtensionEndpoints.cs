using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Extensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Enkidu.Service;

/// <summary>What is installed as extensions. They are put in and taken out as folders, not through the API.</summary>
internal static class ExtensionEndpoints
{
    public static void MapExtensions(this WebApplication app, ExtensionSet extensions, EnkiduPaths paths) =>
        app.MapGet(ApiV1.Extensions, () => TypedResults.Ok(new ExtensionList(
            extensions.Describe(),
            paths.ExtensionsDirectory,
            [.. extensions.Runners.Values.Select(runner => new RunnerInfo(runner.Name, runner.Title)).OrderBy(runner => runner.Title, StringComparer.Ordinal)])));
}
