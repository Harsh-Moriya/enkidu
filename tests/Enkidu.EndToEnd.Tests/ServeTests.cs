using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Tests;

namespace Enkidu.EndToEnd.Tests;

public sealed class ServeTests : IDisposable
{
    private readonly TemporaryHome _home = new();
    private readonly List<Process> _processes = [];
    private readonly CancellationTokenSource _deadline =
        CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

    public ServeTests() => _deadline.CancelAfter(TimeSpan.FromSeconds(60));

    public void Dispose()
    {
        foreach (var process in _processes)
        {
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit();
            }

            process.Dispose();
        }

        _deadline.Dispose();
        _home.Dispose();
    }

    [Fact]
    public async Task Serve_listens_only_where_configured_refuses_a_second_copy_and_stops_when_asked()
    {
        var port = FreePort();
        var injected = FreePort();
        var alsoInjected = FreePort();
        Configure($"service:\n  port: {port}");

        // Settings ASP.NET Core would normally obey must not open further addresses.
        var service = Serve(
            ("ASPNETCORE_URLS", $"http://127.0.0.1:{injected}"),
            ("Kestrel__Endpoints__Extra__Url", $"http://127.0.0.1:{alsoInjected}"));
        var announcement = await service.StandardOutput.ReadLineAsync(_deadline.Token);

        Assert.StartsWith($"enkidu is listening on http://127.0.0.1:{port}/", announcement);
        await Assert.ThrowsAnyAsync<SocketException>(() => ConnectAsync(injected));
        await Assert.ThrowsAnyAsync<SocketException>(() => ConnectAsync(alsoInjected));

        var second = Serve();
        var refusal = await second.StandardError.ReadToEndAsync(_deadline.Token);
        await second.WaitForExitAsync(_deadline.Token);
        // The code that tells the command which started it to wait for the first.
        Assert.Equal(ServeExitCode.HomeInUse, second.ExitCode);
        Assert.StartsWith("enkidu could not run: Another enkidu service", refusal);

        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", new Secrets(_home.Paths, _ => null).Find(Secrets.ApiTokenName));
        using var stop = await client.PostAsync(ApiV1.StopService, content: null, _deadline.Token);

        Assert.Equal(HttpStatusCode.Accepted, stop.StatusCode);
        await service.WaitForExitAsync(_deadline.Token);
        Assert.Equal(0, service.ExitCode);
    }

    [Fact]
    public async Task Serve_explains_a_bad_config_in_one_line()
    {
        Configure("service:\n  port: soon");

        var service = Serve();
        var error = await service.StandardError.ReadToEndAsync(_deadline.Token);
        await service.WaitForExitAsync(_deadline.Token);

        Assert.Equal(1, service.ExitCode);
        var line = Assert.Single(error.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains(_home.Paths.ConfigFile, line);
    }

    private void Configure(string yaml)
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.ConfigFile, yaml);
    }

    private Process Serve(params (string Name, string Value)[] environment)
    {
        var startInfo = EnkiduExecutable.StartInfo("serve");
        startInfo.Environment["ENKIDU_HOME"] = _home.Paths.Home;
        startInfo.Environment["ENKIDU_CONFIG_DIR"] = _home.Paths.ConfigDirectory;
        startInfo.Environment.Remove(Secrets.ApiTokenName);
        foreach (var (name, value) in environment)
        {
            startInfo.Environment[name] = value;
        }

        var process = Process.Start(startInfo)!;
        _processes.Add(process);
        return process;
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private async Task ConnectAsync(int port)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, _deadline.Token);
    }
}
