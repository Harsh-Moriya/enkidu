using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Enkidu.Contracts;
using Enkidu.Core;

namespace Enkidu.Api.Tests;

public sealed partial class WebSignInApiTests : IAsyncLifetime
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

    private async Task StartAsync(string domain = "localhost")
    {
        Directory.CreateDirectory(_host.Paths.Home);
        File.WriteAllText(_host.Paths.ConfigFile, $"sandbox:\n  mode: off\nweb:\n  domain: {domain}\n  port: {WebClient.FreePort()}\n");
        await _host.StartAsync();
    }

    private WebClient Browser(string domain = "localhost")
    {
        var browser = new WebClient(_host.Service.WebAddress!, domain);
        _browsers.Add(browser);
        return browser;
    }

    private async Task<WebPairingCode> CodeAsync()
    {
        using var response = await _host.Client.PostAsync(ApiV1.WebPairing, content: null, Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<WebPairingCode>(Cancellation))!;
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("app.example.test")]
    public async Task A_device_adds_its_passkey_with_a_code_and_signs_in_with_it(string domain)
    {
        await StartAsync(domain);
        var browser = Browser(domain);
        var code = await CodeAsync();

        var before = await browser.StatusAsync(HttpMethod.Get, ApiV1.Status);
        var paired = await browser.PairAsync(code.Code);
        var cookie = browser.SetCookie!;
        var withIt = await browser.StatusAsync(HttpMethod.Get, ApiV1.Status);
        var kept = browser.Cookie;
        var signedOut = await browser.StatusAsync(HttpMethod.Post, "/auth/signout");
        browser.Cookie = kept;
        var afterSignOut = await browser.StatusAsync(HttpMethod.Get, ApiV1.Status);
        browser.Cookie = null;
        var signedIn = await browser.SignInAsync();
        var again = await browser.StatusAsync(HttpMethod.Get, ApiV1.Status);

        Assert.Equal(browser.Origin, code.Url);
        Assert.Equal(
            (HttpStatusCode.Unauthorized, HttpStatusCode.NoContent, HttpStatusCode.OK, HttpStatusCode.NoContent, HttpStatusCode.Unauthorized),
            (before, paired, withIt, signedOut, afterSignOut));
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.OK), (signedIn, again));
        Assert.StartsWith("__Host-enkidu=", cookie);
        var attributes = cookie.ToLowerInvariant().Split("; ")[1..];
        Assert.Equal(["httponly", "max-age=2592000", "path=/", "samesite=strict", "secure"], attributes.Order());
    }

    [Fact]
    public async Task Without_a_session_no_route_answers_and_with_one_only_what_is_listed_does()
    {
        await StartAsync();
        var stranger = Browser();
        var device = Browser();
        await device.PairAsync((await CodeAsync()).Code);
        var routes = _host.Service.Routes.Where(route => !route.Route.StartsWith("/auth", StringComparison.Ordinal)).ToList();
        var reached = new List<string>();

        foreach (var (method, route) in routes)
        {
            var path = Placeholder().Replace(route, Guid.Empty.ToString());
            foreach (var (name, browser, token) in new[] { ("stranger", stranger, false), ("token", stranger, true), ("device", device, false) })
            {
                var status = await browser.StatusAsync(
                    new HttpMethod(method),
                    path,
                    change: request => request.Headers.Authorization = token ? new("Bearer", _host.Token) : null);
                if (status is not (HttpStatusCode.Unauthorized or HttpStatusCode.NotFound))
                {
                    reached.Add($"{name} {method} {route} {(int)status}");
                }
            }
        }

        Assert.True(routes.Count > 40, $"only {routes.Count} routes were found");
        Assert.Equal([$"device GET {ApiV1.Status} 200"], reached);
    }

    [Fact]
    public async Task A_made_up_cookie_and_one_of_a_removed_device_sign_nobody_in()
    {
        await StartAsync();
        var device = Browser();
        await device.PairAsync((await CodeAsync()).Code);
        var forger = Browser();
        forger.Cookie = "__Host-enkidu=" + new string('a', 43);
        var forged = await forger.StatusAsync(HttpMethod.Get, ApiV1.Status);

        new WebStore(new Core.Storage.Database(_host.Paths.DatabaseFile), TimeProvider.System).Remove("phone");
        var removed = await device.StatusAsync(HttpMethod.Get, ApiV1.Status);
        var signIn = await device.SignInAsync();

        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.BadRequest), (forged, removed, signIn));
    }

    [Fact]
    public async Task A_code_adds_one_device_and_a_failed_attempt_does_not_cost_it()
    {
        await StartAsync();
        var (first, second, third) = (Browser(), Browser(), Browser());
        var code = (await CodeAsync()).Code;

        var wrong = await first.PairAsync("AAAA-AAAA");
        first.Authenticator.Origin = "https://elsewhere.example.test";
        var elsewhere = await first.PairAsync(code);
        first.Authenticator.Origin = first.Origin;
        // Both ask while the code is good, and one answers first.
        var one = await first.ChallengeAsync("/auth/pair", new PairRequest(code, "phone"));
        var other = await second.ChallengeAsync("/auth/pair", new PairRequest(code, "tablet"));
        using var won = await first.FinishAsync("/auth/pair/finish", one, first.Authenticator.Create(one.Options));
        using var lost = await second.FinishAsync("/auth/pair/finish", other, second.Authenticator.Create(other.Options));
        var spent = await third.PairAsync(code);

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (wrong, elsewhere));
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (won.StatusCode, lost.StatusCode, spent));
        Assert.Null(second.Cookie);
        Assert.Equal(["phone"], new WebStore(new Core.Storage.Database(_host.Paths.DatabaseFile), TimeProvider.System).Devices().Select(d => d.Name));
    }

    [Fact]
    public async Task An_answer_is_taken_once_and_only_from_the_app_itself()
    {
        await StartAsync();
        var browser = Browser();
        // As a synced passkey does, so that only the answer being taken once stands against sending it again.
        browser.Authenticator.Counts = false;
        await browser.PairAsync((await CodeAsync()).Code);
        browser.Cookie = null;

        var challenge = await browser.ChallengeAsync("/auth/signin");
        var credential = browser.Authenticator.Get(challenge.Options);
        using var first = await browser.FinishAsync("/auth/signin/finish", challenge, credential);
        using var replayed = await browser.FinishAsync("/auth/signin/finish", challenge, credential);
        browser.Authenticator.Origin = "https://elsewhere.example.test";
        var phished = await browser.SignInAsync();
        browser.Authenticator.Origin = browser.Origin;
        using var stranger = Browser().Authenticator;
        var unknown = await browser.ChallengeAsync("/auth/signin");
        using var refused = await browser.FinishAsync("/auth/signin/finish", unknown, stranger.Get(unknown.Options));

        Assert.Equal(
            (HttpStatusCode.NoContent, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest),
            (first.StatusCode, replayed.StatusCode, phished, refused.StatusCode));
    }

    [Fact]
    public async Task A_touch_without_the_fingerprint_or_screen_lock_is_not_enough()
    {
        await StartAsync();
        var browser = Browser();
        var code = (await CodeAsync()).Code;

        browser.Authenticator.Verifies = false;
        var added = await browser.PairAsync(code);
        browser.Authenticator.Verifies = true;
        var verified = await browser.PairAsync(code);
        browser.Authenticator.Verifies = false;
        var signedIn = await browser.SignInAsync();

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.NoContent, HttpStatusCode.BadRequest), (added, verified, signedIn));
    }

    [Fact]
    public async Task Another_host_name_or_a_change_from_elsewhere_is_refused()
    {
        await StartAsync("app.example.test");
        var browser = Browser("app.example.test");

        var rebound = await browser.StatusAsync(HttpMethod.Get, "/", change: request => request.Headers.Host = "elsewhere.example.test");
        var local = await browser.StatusAsync(HttpMethod.Get, "/", change: request => request.Headers.Host = "localhost");
        var foreign = await browser.StatusAsync(HttpMethod.Post, "/auth/signin", change: request =>
        {
            request.Headers.Remove("Origin");
            request.Headers.Add("Origin", "https://elsewhere.example.test");
        });
        var unnamed = await browser.StatusAsync(HttpMethod.Post, "/auth/signin", change: request => request.Headers.Remove("Origin"));

        Assert.Equal(
            (HttpStatusCode.MisdirectedRequest, HttpStatusCode.MisdirectedRequest, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden),
            (rebound, local, foreign, unnamed));
    }

    [Fact]
    public async Task Attempts_from_one_address_are_limited_and_another_address_still_gets_in()
    {
        await StartAsync();
        var browser = Browser();
        var statuses = new List<HttpStatusCode>();
        // The last address is the one the proxy added; what comes before it was written by the client.
        for (var attempt = 0; attempt < 31; attempt++)
        {
            statuses.Add(await browser.StatusAsync(
                HttpMethod.Post, "/auth/signin", change: request => request.Headers.Add("X-Forwarded-For", $"10.0.0.{attempt}, 203.0.113.9")));
        }

        var other = await browser.StatusAsync(
            HttpMethod.Post, "/auth/signin", change: request => request.Headers.Add("X-Forwarded-For", "203.0.113.10"));

        Assert.Equal(Enumerable.Repeat(HttpStatusCode.OK, 30).Append(HttpStatusCode.TooManyRequests), statuses);
        Assert.Equal(HttpStatusCode.OK, other);
    }

    [Fact]
    public async Task The_app_is_served_to_anyone_with_headers_that_keep_it_to_its_own_address()
    {
        await StartAsync("app.example.test");
        var browser = Browser("app.example.test");

        using var page = await browser.SendAsync(HttpMethod.Get, "/");
        var missing = await browser.StatusAsync(HttpMethod.Get, "/assets/none.js");
        var above = await browser.StatusAsync(HttpMethod.Get, "/..%2f..%2fsecrets.env");

        Assert.Equal((HttpStatusCode.OK, "text/html"), (page.StatusCode, page.Content.Headers.ContentType?.MediaType));
        Assert.Contains("default-src 'self'", page.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("frame-ancestors 'none'", page.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", page.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("max-age=31536000", page.Headers.GetValues("Strict-Transport-Security").Single());
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (missing, above));
    }

    [Fact]
    public async Task Signing_in_is_not_on_the_listener_of_the_api()
    {
        await StartAsync();

        using var signIn = await _host.Client.PostAsync("/auth/signin", content: null, Cancellation);
        using var pair = await _host.Client.PostAsJsonAsync("/auth/pair", new PairRequest("AAAA-AAAA", "phone"), Cancellation);
        using var anonymous = new HttpClient { BaseAddress = _host.Service.Address };
        using var page = await anonymous.GetAsync("/", Cancellation);

        Assert.Equal(
            (HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.Unauthorized),
            (signIn.StatusCode, pair.StatusCode, page.StatusCode));
    }

    [Fact]
    public async Task While_the_web_app_is_off_there_is_one_listener_and_no_code()
    {
        await _host.StartAsync();

        using var code = await _host.Client.PostAsync(ApiV1.WebPairing, content: null, Cancellation);
        using var signIn = await _host.Client.PostAsync("/auth/signin", content: null, Cancellation);

        Assert.Null(_host.Service.WebAddress);
        Assert.Equal((HttpStatusCode.Conflict, HttpStatusCode.NotFound), (code.StatusCode, signIn.StatusCode));
    }

    [GeneratedRegex(@"\{[^}]*\}")]
    private static partial Regex Placeholder();
}
