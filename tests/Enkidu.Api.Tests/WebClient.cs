using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Enkidu.Contracts;

namespace Enkidu.Api.Tests;

/// <summary>
/// A browser at the web app's listener: it names the site, says where a change comes from and keeps the session cookie, which
/// <see cref="CookieContainer"/> would not send over HTTP.
/// </summary>
internal sealed class WebClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _host;

    public WebClient(Uri listener, string domain)
    {
        var local = domain == "localhost";
        _host = local ? $"localhost:{listener.Port}" : domain;
        Origin = local ? $"http://{_host}" : $"https://{_host}";
        _http = new HttpClient(new HttpClientHandler { UseCookies = false }) { BaseAddress = listener };
        Authenticator = new SoftAuthenticator(domain, Origin);
    }

    public string Origin { get; }

    public SoftAuthenticator Authenticator { get; }

    /// <summary>The session cookie, as name and value.</summary>
    public string? Cookie { get; set; }

    /// <summary>The last session cookie header the service sent, with its attributes.</summary>
    public string? SetCookie { get; private set; }

    /// <summary>What a computer with a passphrase is known by, as name and value.</summary>
    public string? DeviceCookie { get; set; }

    public string? SetDeviceCookie { get; private set; }

    public static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string path, object? body = null, Action<HttpRequestMessage>? change = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Host = _host;
        if (method != HttpMethod.Get)
        {
            request.Headers.Add("Origin", Origin);
        }

        if (string.Join("; ", new[] { Cookie, DeviceCookie }.OfType<string>()) is { Length: > 0 } kept)
        {
            request.Headers.Add("Cookie", kept);
        }

        change?.Invoke(request);
        // A stream of events has no end to wait for.
        var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ApiTestHost.Cancellation);
        if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            foreach (var cookie in cookies)
            {
                var pair = cookie.Split(';')[0];
                if (pair.StartsWith("__Host-enkidu-device=", StringComparison.Ordinal))
                {
                    (SetDeviceCookie, DeviceCookie) = (cookie, pair);
                }
                else
                {
                    (SetCookie, Cookie) = (cookie, pair.EndsWith('=') ? null : pair);
                }
            }
        }

        return response;
    }

    public async Task<HttpStatusCode> StatusAsync(HttpMethod method, string path, object? body = null, Action<HttpRequestMessage>? change = null)
    {
        using var response = await SendAsync(method, path, body, change);
        return response.StatusCode;
    }

    public async Task<PasskeyChallenge> ChallengeAsync(string path, object? body = null)
    {
        using var response = await SendAsync(HttpMethod.Post, path, body);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<PasskeyChallenge>(ApiTestHost.Cancellation))!;
    }

    public Task<HttpResponseMessage> FinishAsync(string path, PasskeyChallenge challenge, string credential) =>
        SendAsync(HttpMethod.Post, path, new PasskeyAnswer(challenge.Ceremony, JsonElement.Parse(credential)));

    /// <summary>Adds this device with a pairing code, which signs it in.</summary>
    public async Task<HttpStatusCode> PairAsync(string code, string name = "phone")
    {
        using var asked = await SendAsync(HttpMethod.Post, "/auth/pair", new PairRequest(code, name));
        if (!asked.IsSuccessStatusCode)
        {
            return asked.StatusCode;
        }

        var challenge = (await asked.Content.ReadFromJsonAsync<PasskeyChallenge>(ApiTestHost.Cancellation))!;
        using var made = await FinishAsync("/auth/pair/finish", challenge, Authenticator.Create(challenge.Options));
        return made.StatusCode;
    }

    public async Task<HttpStatusCode> SignInAsync()
    {
        var challenge = await ChallengeAsync("/auth/signin");
        using var answered = await FinishAsync("/auth/signin/finish", challenge, Authenticator.Get(challenge.Options));
        return answered.StatusCode;
    }

    /// <summary>Uses the passkey again, as the app asks before what is risky.</summary>
    public async Task<HttpStatusCode> ConfirmAsync()
    {
        var challenge = await ChallengeAsync("/auth/confirm");
        using var answered = await FinishAsync("/auth/confirm/finish", challenge, Authenticator.Get(challenge.Options));
        return answered.StatusCode;
    }

    public void Dispose()
    {
        _http.Dispose();
        Authenticator.Dispose();
    }
}
