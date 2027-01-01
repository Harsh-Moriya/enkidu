using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class AccountApiTests : IAsyncLifetime
{
    private const string SignIn = "/v1/mcp/notes/sign-in";

    private readonly ApiTestHost _host = new();
    private Process _server = null!;
    private Uri _address = null!;
    private WebClient? _browser;

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync()
    {
        (_server, var url) = await StubMcp.StartHttpAsync(folder: AppContext.BaseDirectory, signIn: true);
        _address = new Uri(url);
    }

    public async ValueTask DisposeAsync()
    {
        _browser?.Dispose();
        await _host.DisposeAsync();
        _server.Kill();
        await _server.WaitForExitAsync(CancellationToken.None);
        _server.Dispose();
    }

    private async Task<WebClient> StartAsync()
    {
        Directory.CreateDirectory(_host.Paths.Home);
        File.WriteAllText(_host.Paths.ConfigFile, $"sandbox:\n  mode: off\nweb:\n  domain: localhost\n  port: {TestPorts.Next()}\n");
        File.WriteAllText(
            _host.Paths.McpFile, $"servers:\n  notes:\n    url: {_address}\n  keyed:\n    url: {_address}\n    headers:\n      Authorization: Bearer a-key\n");
        await _host.StartAsync();
        _browser?.Dispose();
        _browser = new WebClient(_host.Service.WebAddress!, "localhost");
        using var paired = await _host.Client.PostAsync(ApiV1.WebPairing, content: null, Cancellation);
        var code = (await paired.Content.ReadFromJsonAsync<WebPairingCode>(Cancellation))!;
        Assert.Equal(HttpStatusCode.NoContent, await _browser.PairAsync(code.Code));
        return _browser;
    }

    // What the user's browser does on the other service's page: it agrees, and is sent back with what follows the address.
    private static async Task<string> AgreeAsync(WebClient browser)
    {
        using var asked = await browser.SendAsync(HttpMethod.Post, SignIn);
        asked.EnsureSuccessStatusCode();
        var page = (await asked.Content.ReadFromJsonAsync<SignInStarted>(Cancellation))!.Url;
        using var there = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        using var sent = await there.GetAsync(page, Cancellation);
        return sent.Headers.Location!.PathAndQuery;
    }

    private async Task<McpTryResult> TryAsync() =>
        (await (await _host.Client.PostAsync("/v1/mcp/notes/try", content: null, Cancellation)).Content.ReadFromJsonAsync<McpTryResult>(Cancellation))!;

    private async Task<string?> StateAsync() =>
        (await _host.Client.GetFromJsonAsync<McpServerDetails>("/v1/mcp/notes", Cancellation))!.SignIn;

    [Fact]
    public async Task A_server_is_signed_in_to_from_the_web_app_and_stays_signed_in_after_a_restart()
    {
        var browser = await StartAsync();
        var before = await TryAsync();
        var without = await browser.StatusAsync(HttpMethod.Post, SignIn);
        await browser.ConfirmAsync();

        var back = await AgreeAsync(browser);
        // The browser may come back with no session of the app's.
        var cookie = browser.Cookie;
        browser.Cookie = null;
        using var answered = await browser.SendAsync(HttpMethod.Get, back);
        var again = await browser.StatusAsync(HttpMethod.Get, back);
        browser.Cookie = cookie;
        var after = await TryAsync();
        var listed = (await _host.Client.GetFromJsonAsync<AccountList>(ApiV1.Accounts, Cancellation))!.Items;
        var kept = await File.ReadAllTextAsync(_host.Paths.AccountsFile, Cancellation);

        Assert.Contains("asks you to sign in", before.Error);
        Assert.Equal(HttpStatusCode.Forbidden, without);
        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
        Assert.Contains("Signed in to", await answered.Content.ReadAsStringAsync(Cancellation));
        // The answer counts once.
        Assert.Equal(HttpStatusCode.BadRequest, again);
        Assert.Null(after.Error);
        Assert.Contains("echo", after.Tools);
        Assert.Equal([new AccountInfo("notes", null, _address.Host, SignInStates.Connected)], listed);
        Assert.Contains("stub-refresh-", kept);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(_host.Paths.AccountsFile));
        }
        Assert.DoesNotContain("stub-", new Secrets(_host.Paths, _ => null).Redact(
            System.Text.Json.JsonDocument.Parse(kept).RootElement.GetProperty(_address.AbsoluteUri).GetProperty("Tokens").GetProperty("AccessToken").GetString()!));

        await _host.StopAsync();
        await _host.StartAsync();

        Assert.Null((await TryAsync()).Error);
        Assert.Equal(SignInStates.Connected, await StateAsync());
    }

    [Fact]
    public async Task A_sign_in_the_other_service_refuses_stores_nothing_and_an_answer_nobody_asked_for_is_refused()
    {
        var browser = await StartAsync();
        await browser.ConfirmAsync();
        var back = await AgreeAsync(browser);
        var state = back[(back.IndexOf("state=", StringComparison.Ordinal) + 6)..];

        var forged = await browser.StatusAsync(HttpMethod.Get, "/oauth/callback?code=made-up&state=made-up");
        using var refused = await browser.SendAsync(HttpMethod.Get, $"/oauth/callback?error=access_denied&state={state}");
        var late = await browser.StatusAsync(HttpMethod.Get, back);
        var without = await browser.StatusAsync(HttpMethod.Get, "/oauth/callback");
        // One that is given a key is not signed in to.
        var keyed = await browser.StatusAsync(HttpMethod.Post, "/v1/mcp/keyed/sign-in");

        Assert.Equal(HttpStatusCode.NotFound, keyed);
        Assert.Null((await _host.Client.GetFromJsonAsync<McpServerDetails>("/v1/mcp/keyed", Cancellation))!.SignIn);
        Assert.Equal(HttpStatusCode.BadRequest, forged);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("access_denied", await refused.Content.ReadAsStringAsync(Cancellation));
        Assert.Equal(HttpStatusCode.BadRequest, late);
        Assert.Equal(HttpStatusCode.BadRequest, without);
        Assert.False(File.Exists(_host.Paths.AccountsFile));
        Assert.Equal(SignInStates.None, await StateAsync());
    }

    [Fact]
    public async Task A_sign_in_the_other_service_ends_is_said_so_and_signing_out_takes_the_passkey_and_forgets_it()
    {
        var browser = await StartAsync();
        await browser.ConfirmAsync();
        using (await browser.SendAsync(HttpMethod.Get, await AgreeAsync(browser)))
        {
        }

        using var there = new HttpClient();
        (await there.PostAsync(new Uri(_address, "/revoke"), content: null, Cancellation)).EnsureSuccessStatusCode();

        var tried = await TryAsync();

        Assert.Contains("sign-in to the MCP server notes has ended", tried.Error);
        Assert.Equal(SignInStates.Ended, await StateAsync());

        await _host.StopAsync();
        await StartAsync();
        var without = await _browser!.StatusAsync(HttpMethod.Delete, SignIn);
        await _browser.ConfirmAsync();
        var signedOut = await _browser.StatusAsync(HttpMethod.Delete, SignIn);

        Assert.Equal(HttpStatusCode.Forbidden, without);
        Assert.Equal(HttpStatusCode.NoContent, signedOut);
        Assert.Equal(SignInStates.None, await StateAsync());
        Assert.Empty((await _host.Client.GetFromJsonAsync<AccountList>(ApiV1.Accounts, Cancellation))!.Items);
    }
}
