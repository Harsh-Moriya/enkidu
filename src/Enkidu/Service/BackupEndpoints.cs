using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Backup;
using Enkidu.Core.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;

namespace Enkidu.Service;

internal static class BackupEndpoints
{
    public static void MapBackup(this WebApplication app, EnkiduPaths paths, Database database, TimeProvider time)
    {
        app.MapGet(ApiV1.Backup, async (HttpContext context) =>
        {
            var started = time.GetUtcNow();
            context.Response.ContentType = "application/zip";
            context.Response.Headers.ContentDisposition = $"attachment; filename=\"enkidu-backup-{started:yyyyMMdd-HHmmss}.zip\"";
            context.Response.Headers.CacheControl = "no-store";
            // Headers go out now, since the first entries take a while to make and the client waits for them.
            await context.Response.StartAsync(context.RequestAborted);
            // The zip writer does not write asynchronously.
            context.Features.Get<IHttpBodyControlFeature>()!.AllowSynchronousIO = true;
            app.Logger.LogInformation("Backup started");
            var files = HomeBackup.Write(context.Response.Body, paths, database, time, context.RequestAborted);
            app.Logger.LogInformation("Backup of {Files} files finished in {Seconds:0.0} seconds", files, (time.GetUtcNow() - started).TotalSeconds);
        });
    }
}
