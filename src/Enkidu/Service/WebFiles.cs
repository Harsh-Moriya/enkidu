using System.Text;
using Microsoft.AspNetCore.Http;

namespace Enkidu.Service;

/// <summary>The built web app, which is inside the program when it was built with it.</summary>
internal static class WebFiles
{
    private const string Prefix = "Web/";

    private static readonly Dictionary<string, byte[]> Files = Read();

    private static readonly byte[] NotBuilt = Encoding.UTF8.GetBytes(
        "<!doctype html><meta charset=\"utf-8\"><title>Enkidu</title><p>The web app is not part of this build of enkidu.</p>");

    public static async Task ServeAsync(HttpContext context)
    {
        var path = context.Request.Path.Value is { } asked && asked != "/" ? asked[1..] : "index.html";
        var file = Files.GetValueOrDefault(path) ?? (path == "index.html" ? NotBuilt : null);
        if (file is null || !(HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        context.Response.ContentType = TypeOf(path);
        context.Response.ContentLength = file.Length;
        // Files under assets have the hash of what is in them in their names; the others are asked for again each time.
        context.Response.Headers.CacheControl =
            path.StartsWith("assets/", StringComparison.Ordinal) ? "public, max-age=31536000, immutable" : "no-cache";
        if (HttpMethods.IsGet(context.Request.Method))
        {
            await context.Response.Body.WriteAsync(file, context.RequestAborted);
        }
    }

    private static string TypeOf(string path) => Path.GetExtension(path) switch
    {
        ".html" => "text/html; charset=utf-8",
        ".js" or ".mjs" => "text/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".webmanifest" => "application/manifest+json",
        _ => "application/octet-stream",
    };

    private static Dictionary<string, byte[]> Read()
    {
        var assembly = typeof(WebFiles).Assembly;
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith(Prefix, StringComparison.Ordinal)))
        {
            using var resource = assembly.GetManifestResourceStream(name)!;
            var content = new MemoryStream();
            resource.CopyTo(content);
            // A build on Windows names folders with backslashes.
            files[name[Prefix.Length..].Replace('\\', '/')] = content.ToArray();
        }

        return files;
    }
}
