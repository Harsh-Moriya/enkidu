using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dapper;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Models;
using Enkidu.Service;
using Enkidu.Core.Storage;
using Enkidu.Core.Tests;

namespace Enkidu.EndToEnd.Tests;

public sealed class ChatTests : IAsyncLifetime
{
    private const string Reply = "A reply from the stand-in, héllo ✓";

    private readonly TemporaryHome _home = new();
    private readonly int _port = FreePort();
    private readonly StubOpenRouter _openRouter = new(FreePort(), Reply);
    private readonly CancellationTokenSource _deadline =
        CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

    private string Root => Path.GetDirectoryName(_home.Paths.Home)!;

    public ValueTask InitializeAsync()
    {
        _deadline.CancelAfter(TimeSpan.FromSeconds(60));
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.ConfigFile, $"service:\n  port: {_port}\n");
        File.WriteAllText(_home.Paths.InstructionsFile, "Mind the cedar.");
        return ValueTask.CompletedTask;
    }

    // A service started by a chat is nobody's child here, so a failed test must hunt it down.
    public async ValueTask DisposeAsync()
    {
        if (await FindServiceAsync(CancellationToken.None) is { } service)
        {
            using var process = Process.GetProcessById(service.ProcessId);
            process.Kill();
            await process.WaitForExitAsync(CancellationToken.None);
        }

        _openRouter.Dispose();
        _deadline.Dispose();
        _home.Dispose();
    }

    [Fact]
    public async Task Chat_starts_a_service_that_outlives_it_and_stop_ends_it()
    {
        // Relative folders must mean the same to the service, which runs somewhere else.
        var first = await RunAsync("héllo ✓\nagain\n/exit\n", []);

        Assert.Equal(0, first.ExitCode);
        Assert.Contains($"> {Reply}", first.Output);
        // The service was given the key and the address, and sends what was said before with each message.
        var (authorization, body) = _openRouter.Requests.Last();
        Assert.Equal("Bearer test-key", authorization);
        using var asked = JsonDocument.Parse(body);
        // The built-in model is asked not to reason, which the service reads from its settings.
        Assert.Equal("none", asked.RootElement.GetProperty("reasoning").GetProperty("effort").GetString());
        var messages = asked.RootElement.GetProperty("messages").EnumerateArray().ToArray();
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Contains("Mind the cedar.", messages[0].GetProperty("content").GetString());
        // The chat's own folder, not the service's.
        Assert.Contains($"The working folder is {Root},", messages[0].GetProperty("content").GetString());
        Assert.Equal("read_file", asked.RootElement.GetProperty("tools")[0].GetProperty("function").GetProperty("name").GetString());
        Assert.Equal(["héllo ✓", Reply, "again"], messages[1..].Select(m => m.GetProperty("content").GetString()));
        Assert.Contains("Starting the enkidu service", first.Errors);
        var service = await FindServiceAsync(_deadline.Token);
        Assert.NotNull(service);

        // The end of the input, as with Ctrl+D, ends a chat too.
        var second = await RunAsync("", ["chat"]);

        Assert.Equal(0, second.ExitCode);
        Assert.Empty(second.Errors);
        Assert.Equal(service.ProcessId, (await FindServiceAsync(_deadline.Token))?.ProcessId);
        Assert.Equal("héllo ✓", QueryFirstUserMessage());

        var stop = await RunAsync("", ["stop"]);

        Assert.Equal(0, stop.ExitCode);
        Assert.StartsWith("The enkidu service has stopped.", stop.Output);
        Assert.Throws<ArgumentException>(() => Process.GetProcessById(service.ProcessId));

        var again = await RunAsync("", ["stop"]);

        Assert.Equal(0, again.ExitCode);
        Assert.StartsWith("The enkidu service is not running.", again.Output);
    }

    [Fact]
    public async Task Chats_started_at_the_same_moment_both_get_a_service()
    {
        // Both start one, and only one of the two can keep the home folder.
        var chats = await Task.WhenAll(RunAsync("", []), RunAsync("", []));
        var stop = await RunAsync("", ["stop"]);

        Assert.All(chats, chat => Assert.Equal(0, chat.ExitCode));
        Assert.Equal(0, stop.ExitCode);
    }

    [Fact]
    public async Task Chat_and_stop_still_reach_a_service_whose_port_and_token_were_changed()
    {
        await RunAsync("/exit\n", []);
        var changed = FreePort();
        File.WriteAllText(_home.Paths.ConfigFile, $"service:\n  port: {changed}\n");
        File.WriteAllText(_home.Paths.SecretsFile, $"{Secrets.ApiTokenName}=changed-token\n");

        var chat = await RunAsync("", []);
        var stop = await RunAsync("", ["stop"]);

        Assert.Equal(0, chat.ExitCode);
        Assert.Contains($"listens on port {_port}. Run `enkidu stop` for port {changed}", chat.Errors);
        Assert.DoesNotContain("Starting", chat.Errors);
        Assert.StartsWith("The enkidu service has stopped.", stop.Output);
    }

    [Fact]
    public async Task Chat_launched_through_the_dotnet_host_can_start_the_service()
    {
        var chat = await RunAsync("/exit\n", [], EnkiduExecutable.HostedStartInfo());
        var stop = await RunAsync("", ["stop"]);

        Assert.Equal(0, chat.ExitCode);
        Assert.StartsWith("The enkidu service has stopped.", stop.Output);
    }

    [Fact]
    public async Task Chat_says_why_the_service_could_not_start()
    {
        // A file where the config directory belongs leaves the service nowhere to keep its token.
        File.WriteAllText(_home.Paths.ConfigDirectory, "");

        var chat = await RunAsync("", []);

        Assert.Equal(1, chat.ExitCode);
        Assert.Contains("enkidu: The service did not start. enkidu could not run:", chat.Errors);
    }

    private async Task<(int ExitCode, string Output, string Errors)> RunAsync(
        string typed, string[] arguments, ProcessStartInfo? startInfo = null)
    {
        startInfo ??= EnkiduExecutable.StartInfo(arguments);
        startInfo.WorkingDirectory = Root;
        startInfo.Environment["ENKIDU_HOME"] = Path.GetFileName(_home.Paths.Home);
        startInfo.Environment["ENKIDU_CONFIG_DIR"] = Path.GetFileName(_home.Paths.ConfigDirectory);
        startInfo.Environment.Remove(Secrets.ApiTokenName);
        // Both set for every run, so that no test can reach the real provider with a real key.
        startInfo.Environment[OpenRouterModel.KeyName] = "test-key";
        startInfo.Environment[EnkiduService.OpenRouterAddressVariable] = _openRouter.Address;
        startInfo.RedirectStandardInput = true;
        startInfo.StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        startInfo.StandardOutputEncoding = Encoding.UTF8;
        using var process = Process.Start(startInfo)!;
        try
        {
            await process.StandardInput.WriteAsync(typed);
            process.StandardInput.Close();
            // Reading to the end also shows that a service left running holds neither pipe open.
            var output = process.StandardOutput.ReadToEndAsync(_deadline.Token);
            var errors = process.StandardError.ReadToEndAsync(_deadline.Token);
            await process.WaitForExitAsync(_deadline.Token);
            return (process.ExitCode, await output, await errors);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
    }

    private async Task<ServiceStatus?> FindServiceAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_home.Paths.SecretsFile))
        {
            return null;
        }

        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{_port}") };
        client.DefaultRequestHeaders.Authorization = new("Bearer", new Secrets(_home.Paths, _ => null).Find(Secrets.ApiTokenName));
        try
        {
            return await client.GetFromJsonAsync<ServiceStatus>(ApiV1.Status, cancellationToken);
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    private string QueryFirstUserMessage()
    {
        using var database = new Database(_home.Paths.DatabaseFile);
        using var connection = database.Open();
        return connection.QueryFirst<string>("SELECT content FROM messages WHERE role = 'user' ORDER BY rowid");
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
