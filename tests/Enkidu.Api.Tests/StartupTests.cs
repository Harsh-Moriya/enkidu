using System.Runtime.Versioning;
using Enkidu.Cli;
using Microsoft.Win32;

namespace Enkidu.Api.Tests;

/// <summary>Starting the service at login, against a key of its own and never the user's real Run key.</summary>
public sealed class StartupTests : IDisposable
{
    private const string Command = "\"C:\\Programs\\enkidu\\enkidu.exe\" status";

    private readonly string _key = $@"Software\EnkiduTests-{Guid.NewGuid():N}";

    public void Dispose()
    {
        if (OperatingSystem.IsWindows())
        {
            Registry.CurrentUser.DeleteSubKeyTree(_key, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void The_command_asks_for_the_status_whichever_way_the_program_was_started()
    {
        // Slashes, which both Windows and Linux read as folder separators.
        Assert.Equal("\"C:/Programs/enkidu/enkidu.exe\" status", Startup.Command("C:/Programs/enkidu/enkidu.exe", ["C:/Programs/enkidu/enkidu.exe"]));
        Assert.Equal(
            "\"C:/dotnet/dotnet.exe\" \"C:/build/enkidu.dll\" status",
            Startup.Command("C:/dotnet/dotnet.exe", ["C:/build/enkidu.dll", "status"]));
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void Turning_it_on_writes_the_value_once_and_off_takes_it_out()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The Run key is Windows only.");
        var entry = new StartupEntry(_key, "Enkidu");

        var off = Startup.Apply("status", entry, Command);
        var on = Startup.Apply("on", entry, Command);
        var written = ReadBack();
        var again = Startup.Apply("on", entry, Command);
        var shown = Startup.Apply("status", entry, Command);
        var taken = Startup.Apply("off", entry, Command);
        var left = ReadBack();
        var already = Startup.Apply("off", entry, Command);

        Assert.Equal("Starting at login is off.", off.Message);
        Assert.Equal(("Starting at login is on. The service starts when you log in to Windows.", Command), (on.Message, written));
        Assert.Equal("Starting at login is already on.", again.Message);
        Assert.Equal($"Starting at login is on, and runs {Command}", shown.Message);
        Assert.Equal(("Starting at login is off.", null), (taken.Message, left));
        Assert.Equal("Starting at login was already off.", already.Message);
        Assert.All(new[] { off, on, again, shown, taken, already }, result => Assert.Equal(0, result.ExitCode));
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void A_value_that_runs_another_program_is_shown_and_turning_it_on_replaces_it()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The Run key is Windows only.");
        var entry = new StartupEntry(_key, "Enkidu");
        entry.Write("\"D:\\old\\enkidu.exe\" status");

        var shown = Startup.Apply("status", entry, Command);
        var replaced = Startup.Apply("on", entry, Command);

        Assert.Equal(
            "Starting at login is on, but it runs \"D:\\old\\enkidu.exe\" status, not this enkidu. Run `enkidu startup on` to change it.",
            shown.Message);
        Assert.Equal(
            "Starting at login is on. It ran \"D:\\old\\enkidu.exe\" status and now runs this enkidu.", replaced.Message);
        Assert.Equal(Command, ReadBack());
    }

    [Fact]
    public async Task On_Linux_the_command_says_it_is_not_available_and_fails()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has it.");
        var installation = new Installation(() => throw new InvalidOperationException(), new Dictionary<string, string>(), "");
        var error = new StringWriter();
        var original = Console.Error;
        Console.SetError(error);
        try
        {
            var exitCode = await CliApp.RunAsync(["startup", "on"], installation, () => Task.FromResult(0));

            Assert.Equal(1, exitCode);
            Assert.Equal($"enkidu: {Startup.Linux}", error.ToString().Trim());
        }
        finally
        {
            Console.SetError(original);
        }
    }

    [SupportedOSPlatform("windows")]
    private string? ReadBack()
    {
        using var run = Registry.CurrentUser.OpenSubKey(_key);
        return run?.GetValue("Enkidu") as string;
    }
}
