using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Enkidu.Core;
using Enkidu.Core.Tests;
using Microsoft.Playwright;

namespace Enkidu.EndToEnd.Tests;

/// <summary>
/// The web app as a person uses it: the published program, a real browser and a passkey in the browser's own virtual
/// authenticator. It needs the app built (<c>npm ci &amp;&amp; npm run build</c> in <c>src/Enkidu.Web</c>) and Chrome or Edge.
/// </summary>
public sealed class WebAppTests : IDisposable
{
    private readonly TemporaryHome _home = new();
    private readonly string _program = Path.Combine(
        Directory.CreateTempSubdirectory("enkidu-web-").FullName, OperatingSystem.IsWindows() ? "enkidu.exe" : "enkidu");

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (File.Exists(_program))
        {
            RunAsync("stop").GetAwaiter().GetResult();
            File.Delete(_program);
        }

        Directory.Delete(Path.GetDirectoryName(_program)!);
        _home.Dispose();
    }

    [Fact]
    public async Task A_device_is_added_with_a_code_signs_in_again_and_is_signed_out_when_removed()
    {
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable("ENKIDU_TEST_PROGRAM") is { Length: > 0 }
                || Directory.Exists(Path.Combine(PublishedProgram.RepositoryRoot, "src", "Enkidu.Web", "dist")),
            "The web app is not built.");
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        await File.WriteAllBytesAsync(_program, await PublishedProgram.ReadAsync(), Cancellation);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(_program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var (servicePort, webPort) = (FreePort(), FreePort());
        Directory.CreateDirectory(_home.Paths.Home);
        await File.WriteAllTextAsync(_home.Paths.ConfigFile, $"service:\n  port: {servicePort}\nsandbox:\n  mode: off\n", Cancellation);
        // Starts the service, saves the address and starts it again with the web app on.
        var on = await RunAsync("web", "on", "localhost", "--port", $"{webPort}");
        var code = (await RunAsync("web", "pair")).Split('\n').Single(line => line.StartsWith("    ", StringComparison.Ordinal)).Trim();

        var context = await browser.NewContextAsync(new() { ViewportSize = new() { Width = 360, Height = 800 }, ColorScheme = ColorScheme.Light });
        var page = await context.NewPageAsync();
        var refused = new List<string>();
        page.Console += (_, message) =>
        {
            if (message.Text.Contains("Content Security Policy", StringComparison.Ordinal))
            {
                refused.Add(message.Text);
            }
        };
        page.PageError += (_, error) => refused.Add(error);
        await AddAuthenticatorAsync(context, page);
        var signedIn = page.GetByRole(AriaRole.Heading, new() { Name = "Signed in" });

        await page.GotoAsync($"http://localhost:{webPort}/");
        await page.GetByLabel("Pairing code").FillAsync(code.ToLowerInvariant());
        await page.GetByRole(AriaRole.Button, new() { Name = "Continue with fingerprint" }).ClickAsync();
        await Assertions.Expect(signedIn).ToBeVisibleAsync();
        // Nothing is wider than the phone, which would let the screen be dragged sideways.
        Assert.Equal(0, await page.Locator("main").EvaluateAsync<int>("main => main.scrollWidth - main.clientWidth"));
        // The release's number, without the commit it was built from.
        await Assertions.Expect(page.Locator("main")).ToContainTextAsync(new Regex(@"signed in to Enkidu \d+\.\d+\.\d+\. "));
        await page.ReloadAsync();
        await Assertions.Expect(signedIn).ToBeVisibleAsync();

        await page.GetByRole(AriaRole.Button, new() { Name = "Dark" }).ClickAsync();
        await page.ReloadAsync();
        await Assertions.Expect(page.Locator("html")).ToHaveAttributeAsync("data-theme", "dark");
        await Assertions.Expect(page.Locator("meta[name=theme-color]")).ToHaveAttributeAsync("content", "#0c0d0c");

        await page.GetByRole(AriaRole.Button, new() { Name = "Sign out" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in with fingerprint" }).ClickAsync();
        await Assertions.Expect(signedIn).ToBeVisibleAsync();

        await RunAsync("web", "remove", "My phone");
        await page.ReloadAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in with fingerprint" }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Alert)).ToHaveTextAsync("The passkey was not accepted.");

        Assert.Contains($"http://localhost:{webPort}", on);
        Assert.Empty(refused);
    }

    private static async Task AddAuthenticatorAsync(IBrowserContext context, IPage page)
    {
        var devtools = await context.NewCDPSessionAsync(page);
        await devtools.SendAsync("WebAuthn.enable");
        await devtools.SendAsync("WebAuthn.addVirtualAuthenticator", new Dictionary<string, object>
        {
            ["options"] = new Dictionary<string, object>
            {
                ["protocol"] = "ctap2",
                ["transport"] = "internal",
                ["hasResidentKey"] = true,
                ["hasUserVerification"] = true,
                ["isUserVerified"] = true,
                ["automaticPresenceSimulation"] = true,
            },
        });
    }

    // A browser that is already on the computer, so that nothing is downloaded. There is none for Linux on ARM.
    private static async Task<IBrowser> LaunchAsync(IPlaywright playwright)
    {
        var reasons = new List<string>();
        foreach (var channel in new[] { "chrome", "msedge" })
        {
            try
            {
                return await playwright.Chromium.LaunchAsync(new() { Channel = channel });
            }
            catch (PlaywrightException exception)
            {
                reasons.Add(exception.Message);
            }
        }

        // On the build machines that have one, a browser that does not start is a failure and not a reason to pass over it.
        Assert.SkipWhen(
            Environment.GetEnvironmentVariable("CI") != "true" || RuntimeInformation.OSArchitecture == Architecture.Arm64,
            "Neither Chrome nor Edge starts here.");
        throw new InvalidOperationException($"No browser started. {string.Join(' ', reasons)}");
    }

    private async Task<string> RunAsync(params string[] arguments)
    {
        var start = new ProcessStartInfo(_program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["ENKIDU_HOME"] = _home.Paths.Home;
        start.Environment["ENKIDU_CONFIG_DIR"] = _home.Paths.ConfigDirectory;
        start.Environment.Remove(Secrets.ApiTokenName);
        using var process = Process.Start(start)!;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
        var errors = process.StandardError.ReadToEndAsync(deadline.Token);
        await process.WaitForExitAsync(deadline.Token);
        Assert.True(process.ExitCode == 0, $"enkidu {string.Join(' ', arguments)} failed: {await errors}");
        return (await output).ReplaceLineEndings("\n");
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
