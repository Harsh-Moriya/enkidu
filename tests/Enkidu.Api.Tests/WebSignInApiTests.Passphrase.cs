using System.Net;
using System.Net.Http.Json;
using Enkidu.Contracts;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed partial class WebSignInApiTests
{
    private const string Words = "correct horse battery";

    private async Task<HttpStatusCode> AddWithPassphraseAsync(WebClient browser, string? passphrase = Words, string? code = null, string name = "laptop") =>
        await browser.StatusAsync(
            HttpMethod.Post, "/auth/pair/passphrase", new PassphrasePairRequest(code ?? (await CodeAsync()).Code, name, passphrase));

    private static Task<HttpStatusCode> TypeAsync(WebClient browser, string passphrase, string path = "/auth/passphrase") =>
        browser.StatusAsync(HttpMethod.Post, path, new PassphraseRequest(passphrase));

    private static async Task<string?> ComputerAsync(WebClient browser)
    {
        using var response = await browser.SendAsync(HttpMethod.Get, "/auth/device");
        return (await response.Content.ReadFromJsonAsync<DeviceSignIn>(Cancellation))!.Name;
    }

    [Fact]
    public async Task A_chat_is_told_where_the_web_app_is()
    {
        var model = new ListedModel(ListedModel.Says("Hello."), ListedModel.Says("Greeting"));
        await StartAsync("app.example.com", model);
        var chat = await _host.CreateConversationAsync();
        using var stream = await _host.FollowAsync(chat);

        await _host.PostAsync(chat, "hello");
        await stream.UntilAsync(EventTypes.TurnCompleted);

        Assert.Contains(model.Requests, request => request.SystemPrompt?.Contains("at https://app.example.com.") == true);
    }

    [Fact]
    public async Task A_computer_adds_a_passphrase_with_a_code_and_signs_in_with_it()
    {
        await StartAsync();
        var browser = Browser();

        var before = await ComputerAsync(browser);
        var added = await AddWithPassphraseAsync(browser);
        var cookie = browser.SetDeviceCookie!;
        var signedIn = await browser.StatusAsync(HttpMethod.Get, ApiV1.Status);
        await browser.StatusAsync(HttpMethod.Post, "/auth/signout");
        var signedOut = await browser.StatusAsync(HttpMethod.Get, ApiV1.Status);
        var offered = await ComputerAsync(browser);
        var wrong = await TypeAsync(browser, "correct horse stapler");
        var right = await TypeAsync(browser, Words);
        var again = await browser.StatusAsync(HttpMethod.Get, ApiV1.Status);

        Assert.Equal((null, "laptop"), (before, offered));
        Assert.Equal(
            (HttpStatusCode.NoContent, HttpStatusCode.OK, HttpStatusCode.Unauthorized, HttpStatusCode.BadRequest, HttpStatusCode.NoContent, HttpStatusCode.OK),
            (added, signedIn, signedOut, wrong, right, again));
        Assert.StartsWith("__Host-enkidu-device=", cookie);
        Assert.Contains("max-age=34560000", cookie);
        Assert.Contains("httponly", cookie);
        Assert.Contains("secure", cookie);
        Assert.Contains("samesite=strict", cookie);
    }

    [Fact]
    public async Task A_passphrase_is_taken_only_from_the_browser_that_was_added_with_it_and_only_so_many_times()
    {
        await StartAsync();
        var computer = Browser();
        var stranger = Browser();
        await AddWithPassphraseAsync(computer);
        await computer.StatusAsync(HttpMethod.Post, "/auth/signout");

        var elsewhere = await TypeAsync(stranger, Words);
        stranger.DeviceCookie = "__Host-enkidu-device=" + new string('a', 43);
        var forged = await TypeAsync(stranger, Words);
        for (var i = 0; i < 5; i++)
        {
            await TypeAsync(computer, "a wrong passphrase");
        }

        var locked = await TypeAsync(computer, Words);

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (elsewhere, forged, locked));
        Assert.Equal(HttpStatusCode.Unauthorized, await computer.StatusAsync(HttpMethod.Get, ApiV1.Status));
    }

    [Fact]
    public async Task What_is_risky_takes_the_passphrase_of_the_computer_again_and_each_device_confirms_its_own_way()
    {
        await StartAsync();
        var computer = Browser();
        var phone = Browser();
        var stranger = Browser();
        await AddWithPassphraseAsync(computer);
        await phone.PairAsync((await CodeAsync()).Code);
        var path = ApiV1.ProviderKey("openrouter");
        var key = new SetKeyRequest("sk-or-a-key-for-the-test");

        var before = await computer.StatusAsync(HttpMethod.Put, path, key);
        var wrong = await TypeAsync(computer, "a wrong passphrase", "/auth/confirm/passphrase");
        var stillBefore = await computer.StatusAsync(HttpMethod.Put, path, key);
        var confirmed = await TypeAsync(computer, Words, "/auth/confirm/passphrase");
        var after = await computer.StatusAsync(HttpMethod.Put, path, key);
        // Asked for the passkey it has none of, the service says so, and the app asks for the passphrase.
        using var asked = await computer.SendAsync(HttpMethod.Post, "/auth/confirm");
        var passkeyOfComputer = asked.StatusCode;
        Assert.Contains(ErrorCodes.PassphraseNeeded, await asked.Content.ReadAsStringAsync(Cancellation));
        var passphraseOfPhone = await TypeAsync(phone, Words, "/auth/confirm/passphrase");
        var signedOut = await TypeAsync(stranger, Words, "/auth/confirm/passphrase");

        Assert.Equal(
            (HttpStatusCode.Forbidden, HttpStatusCode.BadRequest, HttpStatusCode.Forbidden, HttpStatusCode.NoContent, HttpStatusCode.OK),
            (before, wrong, stillBefore, confirmed, after));
        Assert.Equal(
            (HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized), (passkeyOfComputer, passphraseOfPhone, signedOut));
    }

    [Fact]
    public async Task A_passphrase_that_is_too_short_or_a_wrong_code_adds_nothing_and_a_removed_computer_is_forgotten()
    {
        await StartAsync();
        var browser = Browser();
        var code = (await CodeAsync()).Code;

        var shortOne = await AddWithPassphraseAsync(browser, "too short", code);
        var wrongCode = await AddWithPassphraseAsync(browser, Words, "AAAA-AAAA");
        var none = await ComputerAsync(browser);
        var added = await AddWithPassphraseAsync(browser, Words, code);
        var usedUp = await AddWithPassphraseAsync(Browser(), Words, code);
        using var removed = await _host.Client.DeleteAsync($"{ApiV1.WebDevices}?name=laptop", Cancellation);
        var forgotten = await ComputerAsync(browser);
        var refused = await TypeAsync(browser, Words);

        Assert.Equal(
            (HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.NoContent, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest),
            (shortOne, wrongCode, added, usedUp, refused));
        Assert.Equal((null, null), (none, forgotten));
    }
}
