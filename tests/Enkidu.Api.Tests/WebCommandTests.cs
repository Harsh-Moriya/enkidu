using System.CommandLine;
using System.Net;
using System.Net.Sockets;
using Enkidu.Cli;
using Enkidu.Contracts;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class WebCommandTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();
    private int _restarts;

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    private string Config => File.ReadAllText(_host.Paths.ConfigFile);

    private ServiceClient Client() => new(new ServiceEndpoint(_host.Service.Address, _host.Token));

    public async ValueTask InitializeAsync() => await _host.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task Turning_it_on_saves_the_address_and_after_the_restart_a_device_can_be_added_and_removed()
    {
        var port = TestPorts.Next();
        var off = await RunAsync("status");

        var on = await RunAsync("on", "Localhost", "--port", $"{port}");
        var saved = Config;
        await _host.StartAsync();
        var code = await RunAsync("pair");
        using var browser = new WebClient(_host.Service.WebAddress!, "localhost");
        var paired = await browser.PairAsync(code.Split('\n').Single(line => line.StartsWith("    ", StringComparison.Ordinal)).Trim(), "my\u001b phone");
        var devices = await RunAsync("devices");
        var status = await RunAsync("status");
        var removed = await RunAsync("remove", "MY PHONE");
        var after = await browser.StatusAsync(HttpMethod.Get, ApiV1.Status);

        Assert.Contains("is off", off);
        Assert.Contains($"will be served at http://localhost:{port}", on);
        Assert.Contains($"web:\n  domain: localhost\n  port: {port}\n", saved.ReplaceLineEndings("\n"));
        Assert.Contains($"open http://localhost:{port}", code);
        Assert.Equal(HttpStatusCode.NoContent, paired);
        Assert.Contains("my phone  added ", devices);
        Assert.Contains("Devices: 1", status);
        Assert.Contains("signed out", removed);
        Assert.Equal(HttpStatusCode.Unauthorized, after);
        Assert.Contains("No device has been added", await RunAsync("devices"));
        Assert.Equal(1, _restarts);
    }

    [Fact]
    public async Task Turning_it_off_takes_out_the_address_and_restarts_only_when_it_was_on()
    {
        var already = await RunAsync("off");
        await RunAsync("on", "app.example.com");
        var on = Config;
        var off = await RunAsync("off");

        Assert.Contains("already off", already);
        Assert.Contains("domain: app.example.com", on);
        Assert.Contains("is off", off);
        Assert.DoesNotContain("web:", Config);
        Assert.Equal(2, _restarts);
    }

    [Theory]
    [InlineData("https://app.example.com", "not a host name")]
    [InlineData("203.0.113.7", "not a host name")]
    public async Task An_address_that_cannot_be_used_is_refused_and_nothing_changes(string domain, string said)
    {
        var before = Config;

        var failure = await Assert.ThrowsAsync<ServiceException>(() => RunAsync("on", domain));

        Assert.Contains(said, failure.Message);
        Assert.Equal((before, 0), (Config, _restarts));
    }

    [Fact]
    public async Task A_port_that_is_taken_or_is_the_services_own_is_refused()
    {
        using var taken = new TcpListener(IPAddress.Loopback, 0);
        taken.Start();
        var port = ((IPEndPoint)taken.LocalEndpoint).Port;
        var before = Config;
        using var service = Client();

        var other = await Assert.ThrowsAsync<ServiceException>(() => service.SetWebAsync("localhost", port, Cancellation));
        var own = await Assert.ThrowsAsync<ServiceException>(() => service.SetWebAsync("localhost", 47318, Cancellation));
        var gone = await Assert.ThrowsAsync<ServiceException>(() => service.RemoveWebDeviceAsync("nobody", Cancellation));
        var off = await Assert.ThrowsAsync<ServiceException>(() => service.MakeWebPairingCodeAsync(Cancellation));

        Assert.Contains("Another program", other.Message);
        Assert.Contains("47318", own.Message);
        Assert.Contains("nobody", gone.Message);
        Assert.Contains("enkidu web on", off.Message);
        Assert.Equal(before, Config);
    }

    private async Task<string> RunAsync(params string[] arguments)
    {
        var output = new StringWriter();
        var installation = new Installation(
            () => new ServiceEndpoint(_host.Service.Address, _host.Token), new Dictionary<string, string>(), "logs");
        await new RootCommand
        {
            WebCommands.Create(installation, () => output, () =>
            {
                _restarts++;
                return Task.CompletedTask;
            }),
        }
            .Parse(["web", .. arguments])
            .InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, Cancellation);
        return output.ToString().ReplaceLineEndings("\n");
    }
}
