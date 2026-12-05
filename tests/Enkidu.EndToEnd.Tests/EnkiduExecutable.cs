using System.Diagnostics;

namespace Enkidu.EndToEnd.Tests;

internal static class EnkiduExecutable
{
    /// <summary>The built <c>enkidu</c> executable with its output captured.</summary>
    public static ProcessStartInfo StartInfo(params string[] arguments) =>
        Captured(Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "enkidu.exe" : "enkidu"), arguments);

    /// <summary>The same program run as <c>dotnet enkidu.dll</c>.</summary>
    public static ProcessStartInfo HostedStartInfo(params string[] arguments) =>
        Captured("dotnet", [Path.Combine(AppContext.BaseDirectory, "enkidu.dll"), .. arguments]);

    private static ProcessStartInfo Captured(string executable, string[] arguments) =>
        new(executable, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
}
