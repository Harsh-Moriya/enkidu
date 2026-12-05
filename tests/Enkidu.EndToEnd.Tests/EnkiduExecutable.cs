using System.Diagnostics;

namespace Enkidu.EndToEnd.Tests;

internal static class EnkiduExecutable
{
    /// <summary>The built <c>enkidu</c> executable with its output captured.</summary>
    public static ProcessStartInfo StartInfo(params string[] arguments) =>
        new(Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "enkidu.exe" : "enkidu"), arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
}
