using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Tests;
using Enkidu.Service;

namespace Enkidu.Api.Tests;

public sealed class ServiceTests : IDisposable
{
    private readonly TemporaryHome _home = new();

    public void Dispose() => _home.Dispose();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private string Token => new Secrets(_home.Paths, _ => null).Find(Secrets.ApiTokenName)!;

    [Fact]
    public async Task A_new_home_serves_status_on_the_loopback_address()
    {
        await using var service = await StartAsync();
        using var client = Client(service, $"Bearer {Token}");

        var status = await client.GetFromJsonAsync<ServiceStatus>(ApiV1.Status, Cancellation);

        Assert.Equal("127.0.0.1", service.Address.Host);
        Assert.Equal((ProductVersion.Current, ApiV1.Version, Environment.ProcessId), (status!.Version, status.ApiVersion, status.ProcessId));
        Assert.Equal(_home.Paths.RealHome, status.Home);
        Assert.Equal(("auto", false, 2048, 512), (status.Sandbox!.Mode, status.Sandbox.Network, status.Sandbox.MemoryMb, status.Sandbox.Processes));
        Assert.Equal(OperatingSystem.IsLinux(), status.Sandbox.Available);
        Assert.Equal(OperatingSystem.IsLinux() ? null : "Programs are confined on Linux only.", status.Sandbox.Reason);
        Assert.True(File.Exists(_home.Paths.ConfigFile));
        Assert.True(File.Exists(_home.Paths.DatabaseFile));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Bearer wrong")]
    [InlineData("Bearer ")]
    [InlineData("Bearer {token}x")]
    [InlineData("Basic {token}")]
    [InlineData("{token}")]
    public async Task Every_request_without_the_exact_token_is_refused(string? authorization)
    {
        await using var service = await StartAsync();
        using var client = Client(service, authorization?.Replace("{token}", Token));

        foreach (var (method, path) in new[]
        {
            (HttpMethod.Get, ApiV1.Status),
            (HttpMethod.Post, ApiV1.StopService),
            (HttpMethod.Get, "/v1/no-such-thing"),
        })
        {
            using var response = await client.SendAsync(new HttpRequestMessage(method, path), Cancellation);

            await AssertProblemAsync(response, HttpStatusCode.Unauthorized, ErrorCodes.Unauthorized);
            Assert.Equal("Bearer", response.Headers.WwwAuthenticate.ToString());
        }

        // The refused stop request must not have stopped anything.
        using var owner = Client(service, $"bearer {Token}");
        using var status = await owner.GetAsync(ApiV1.Status, Cancellation);
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
    }

    [Theory]
    [InlineData("/v1/no-such-thing", HttpStatusCode.NotFound, ErrorCodes.NotFound)]
    [InlineData(ApiV1.StopService, HttpStatusCode.MethodNotAllowed, ErrorCodes.MethodNotAllowed)]
    public async Task Requests_the_api_cannot_serve_are_problem_details(string path, HttpStatusCode expected, string code)
    {
        await using var service = await StartAsync();
        using var client = Client(service, $"Bearer {Token}");

        using var response = await client.GetAsync(path, Cancellation);

        await AssertProblemAsync(response, expected, code);
    }

    [Fact]
    public async Task A_stop_request_is_accepted_and_then_shuts_the_service_down()
    {
        var service = await StartAsync();
        using var client = Client(service, $"Bearer {Token}");

        using var response = await client.PostAsync(ApiV1.StopService, content: null, Cancellation);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        await service.WaitForShutdownAsync().WaitAsync(TimeSpan.FromSeconds(20), Cancellation);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(ApiV1.Status, Cancellation));
        await service.DisposeAsync();
        await using var next = await StartAsync();
    }

    [Fact]
    public async Task A_second_service_on_the_same_home_is_refused_and_the_first_carries_on()
    {
        await using var first = await StartAsync();

        var exception = await Assert.ThrowsAsync<HomeInUseException>(() => StartAsync());

        Assert.Contains(_home.Paths.Home, exception.Message);
        using var client = Client(first, $"Bearer {Token}");
        using var status = await client.GetAsync(ApiV1.Status, Cancellation);
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
    }

    [Fact]
    public async Task A_taken_port_fails_the_start_and_leaves_the_home_free()
    {
        using var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();

        await Assert.ThrowsAsync<IOException>(() => StartAsync(((IPEndPoint)other.LocalEndpoint).Port));

        await using var service = await StartAsync();
    }

    [Fact]
    public async Task A_bad_config_fails_the_start_is_logged_and_leaves_the_home_free()
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.ConfigFile, "service:\n  port: soon");

        await Assert.ThrowsAsync<InvalidDataException>(() => StartAsync());

        Assert.Contains("The service failed to start", ReadLog());
        File.Delete(_home.Paths.ConfigFile);
        await using var service = await StartAsync();
    }

    [Fact]
    public async Task A_service_on_Windows_leaves_room_in_the_thread_pool_for_the_programs_it_runs()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows holds a thread to read what a program writes.");

        await using var service = await StartAsync();

        ThreadPool.GetMinThreads(out var workers, out _);
        Assert.True(workers >= ThreadFloor.Windows, $"The floor is {workers} threads.");
    }

    [Fact]
    public async Task A_token_from_the_environment_is_the_one_required()
    {
        await using var service = await EnkiduService.StartAsync(
            _home.Paths, name => name == Secrets.ApiTokenName ? "from-environment" : null, port: 0, cancellationToken: Cancellation);
        using var client = Client(service, "Bearer from-environment");

        using var status = await client.GetAsync(ApiV1.Status, Cancellation);

        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        Assert.False(File.Exists(_home.Paths.SecretsFile));
    }

    [Fact]
    public async Task A_running_service_records_where_it_listens_until_it_stops()
    {
        await using (var service = await StartAsync())
        {
            Assert.Equal(new ServiceRecord(service.Address, Environment.ProcessId), ServiceRecord.FindRunning(_home.Paths));
        }

        Assert.False(File.Exists(_home.Paths.ServiceFile));
    }

    [Fact]
    public async Task A_token_changed_in_the_file_replaces_the_old_one_at_once()
    {
        await using var service = await StartAsync();
        var old = Token;

        File.WriteAllText(_home.Paths.SecretsFile, $"{Secrets.ApiTokenName}=replacement\n");

        Assert.Equal(HttpStatusCode.Unauthorized, await StatusCodeAsync(service, old));
        Assert.Equal(HttpStatusCode.OK, await StatusCodeAsync(service, "replacement"));
        // A file caught while it is being saved must not lock everyone out.
        File.WriteAllText(_home.Paths.SecretsFile, "");
        Assert.Equal(HttpStatusCode.OK, await StatusCodeAsync(service, "replacement"));
    }

    [Fact]
    public async Task The_log_records_refusals_as_json_and_never_holds_the_token()
    {
        string token;
        await using (var service = await StartAsync())
        {
            token = Token;
            // A near miss carries the whole token, so logging the header would leak it.
            using var client = Client(service, $"Bearer {token}x");
            using var response = await client.GetAsync($"{ApiV1.Status}?key={token}", Cancellation);
        }

        var log = ReadLog();
        Assert.All(log.Split('\n', StringSplitOptions.RemoveEmptyEntries), line => JsonDocument.Parse(line).Dispose());
        Assert.Contains("missing or wrong token", log);
        Assert.Contains("Service stopped", log);
        Assert.DoesNotContain(token, log);
    }

    private Task<EnkiduService> StartAsync(int port = 0) =>
        EnkiduService.StartAsync(_home.Paths, _ => null, port, cancellationToken: Cancellation);

    private static async Task<HttpStatusCode> StatusCodeAsync(EnkiduService service, string token)
    {
        using var client = Client(service, $"Bearer {token}");
        using var response = await client.GetAsync(ApiV1.Status, Cancellation);
        return response.StatusCode;
    }

    private static HttpClient Client(EnkiduService service, string? authorization)
    {
        var client = new HttpClient { BaseAddress = service.Address };
        if (authorization is not null)
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", authorization);
        }

        return client;
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Cancellation);
        Assert.Equal(code, problem.GetProperty("code").GetString());
    }

    private string ReadLog()
    {
        var file = Assert.Single(Directory.GetFiles(_home.Paths.LogDirectory));
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        return reader.ReadToEnd();
    }
}
