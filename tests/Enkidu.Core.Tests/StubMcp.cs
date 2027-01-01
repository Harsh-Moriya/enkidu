using System.Diagnostics;

namespace Enkidu.Core.Tests;

/// <summary>The stub MCP server, as a program to start and as one to call at an address.</summary>
internal static class StubMcp
{
    public static string Program =>
        Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Enkidu.StubMcp.exe" : "Enkidu.StubMcp");

    /// <summary>Starts it at a loopback address; the process is stopped by the caller.</summary>
    public static async Task<(Process Process, string Url)> StartHttpAsync(
        string? bearer = null, string folder = "", bool signIn = false, bool google = false, bool microsoft = false)
    {
        string[] arguments = bearer is not null ? ["--http", "--bearer", bearer]
            : signIn ? ["--http", "--sign-in"]
            : google ? ["--http", "--google"]
            : microsoft ? ["--http", "--microsoft"]
            : ["--http"];
        var info = new ProcessStartInfo(Program, arguments)
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            WorkingDirectory = folder,
        };
        var process = Process.Start(info)!;
        var url = await process.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken);
        return (process, url ?? throw new InvalidOperationException("The stub MCP server said nothing."));
    }

    /// <summary>An <c>mcp.yaml</c> entry that starts the stub, with more fields after it.</summary>
    public static string Entry(string name, string more = "") =>
        $"servers:\n  {name}:\n    command: '{Program}'\n{more}";
}
