using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Enkidu.EndToEnd.Tests;

/// <summary>
/// The program as a release holds it: one file that needs no .NET. It is the file that <c>ENKIDU_TEST_PROGRAM</c> names, or
/// else one published here, once for the whole run, which takes a while.
/// </summary>
internal static class PublishedProgram
{
    private static readonly Lazy<Task<byte[]>> Bytes = new(ReadOrPublishAsync);

    /// <summary>The folder with Enkidu.slnx in it.</summary>
    public static string RepositoryRoot { get; } = FindRoot();

    public static Task<byte[]> ReadAsync() => Bytes.Value;

    private static async Task<byte[]> ReadOrPublishAsync()
    {
        if (Environment.GetEnvironmentVariable("ENKIDU_TEST_PROGRAM") is { Length: > 0 } named)
        {
            return await File.ReadAllBytesAsync(named);
        }

        var output = Directory.CreateTempSubdirectory("enkidu-published-").FullName;
        try
        {
            var platform = OperatingSystem.IsWindows() ? "win-x64" : RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "linux-arm64" : "linux-x64";
            // Not compressed, which would take longer to make than the tests save, and is not what these tests are about.
            var start = new ProcessStartInfo("dotnet", ["publish", "src/Enkidu", "-c", "Release", "-r", platform, "-p:EnableCompressionInSingleFile=false", "-o", output])
            {
                WorkingDirectory = RepositoryRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var process = Process.Start(start)!;
            var text = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"dotnet publish failed:\n{await text}\n{await errors}");
            }

            return await File.ReadAllBytesAsync(Path.Combine(output, OperatingSystem.IsWindows() ? "enkidu.exe" : "enkidu"));
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    }

    private static string FindRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "Enkidu.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("Enkidu.slnx was not found above the tests.");
    }
}
