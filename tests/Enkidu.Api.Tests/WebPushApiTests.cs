using System.Net;
using System.Net.Http.Json;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class WebPushApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();
    private readonly List<WebClient> _browsers = [];

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        _browsers.ForEach(browser => browser.Dispose());
        await _host.DisposeAsync();
    }

    private async Task<WebClient> PairedAsync(string domain = "localhost", string name = "phone")
    {
        if (_browsers.Count == 0)
        {
            Directory.CreateDirectory(_host.Paths.Home);
            File.WriteAllText(_host.Paths.ConfigFile, $"sandbox:\n  mode: off\nweb:\n  domain: {domain}\n  port: {WebClient.FreePort()}\n");
            await _host.StartAsync();
        }

        var browser = new WebClient(_host.Service.WebAddress!, domain);
        _browsers.Add(browser);
        using var response = await _host.Client.PostAsync(ApiV1.WebPairing, content: null, Cancellation);
        var code = (await response.Content.ReadFromJsonAsync<WebPairingCode>(Cancellation))!;
        Assert.Equal(HttpStatusCode.NoContent, await browser.PairAsync(code.Code, name));
        return browser;
    }

    private static async Task<WebPushState> StateAsync(WebClient device)
    {
        using var response = await device.SendAsync(HttpMethod.Get, ApiV1.WebPush);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<WebPushState>(Cancellation))!;
    }

    [Fact]
    public async Task A_device_turns_its_own_notifications_on_and_off_with_one_key_that_is_kept_as_a_secret()
    {
        var phone = await PairedAsync();
        var tablet = await PairedAsync(name: "tablet");
        using var browser = new PushBrowser("https://push.example/phone");

        var before = await StateAsync(phone);
        var put = await phone.StatusAsync(HttpMethod.Put, ApiV1.WebPush, browser.Subscription(details: false));
        var (on, other) = (await StateAsync(phone), await StateAsync(tablet));
        var signedOut = await phone.StatusAsync(HttpMethod.Post, "/auth/signout");
        await phone.SignInAsync();
        var afterSignOut = await StateAsync(phone);
        await phone.StatusAsync(HttpMethod.Put, ApiV1.WebPush, browser.Subscription());
        var deleted = await phone.StatusAsync(HttpMethod.Delete, ApiV1.WebPush);

        Assert.Equal((false, true), (before.On, before.Details));
        Assert.Equal(HttpStatusCode.NoContent, put);
        Assert.Equal((true, false, false), (on.On, on.Details, other.On));
        Assert.Equal(before.PublicKey, other.PublicKey);
        Assert.Equal(HttpStatusCode.NoContent, signedOut);
        Assert.False(afterSignOut.On);
        Assert.Equal(HttpStatusCode.NoContent, deleted);
        Assert.False((await StateAsync(phone)).On);
        var secrets = new Secrets(_host.Paths, _ => null);
        var kept = secrets.Find(Secrets.PushKeyName)!;
        Assert.StartsWith(before.PublicKey + ".", kept);
        Assert.Equal("[secret removed]", secrets.Redact(kept));
    }

    [Theory]
    [InlineData("app.example.test", "http://127.0.0.1:9/push")]
    [InlineData("localhost", "http://push.example/phone")]
    [InlineData("localhost", "ftp://push.example/phone")]
    [InlineData("localhost", "phone")]
    public async Task An_address_that_is_no_push_service_is_refused(string domain, string endpoint)
    {
        var phone = await PairedAsync(domain);
        using var browser = new PushBrowser(endpoint);

        Assert.Equal(HttpStatusCode.BadRequest, await phone.StatusAsync(HttpMethod.Put, ApiV1.WebPush, browser.Subscription()));
        Assert.False((await StateAsync(phone)).On);
    }

    [Fact]
    public async Task Keys_of_the_wrong_length_are_refused_and_the_command_line_has_no_notifications()
    {
        var phone = await PairedAsync();
        using var browser = new PushBrowser("https://push.example/phone");
        var good = browser.Subscription();

        Assert.Equal(HttpStatusCode.BadRequest, await phone.StatusAsync(HttpMethod.Put, ApiV1.WebPush, good with { P256dh = good.Auth }));
        Assert.Equal(HttpStatusCode.BadRequest, await phone.StatusAsync(HttpMethod.Put, ApiV1.WebPush, good with { Auth = "not base64!" }));
        using var fromTheCommandLine = await _host.Client.PutAsJsonAsync(ApiV1.WebPush, good, Cancellation);
        Assert.Equal(HttpStatusCode.Conflict, fromTheCommandLine.StatusCode);
    }
}
