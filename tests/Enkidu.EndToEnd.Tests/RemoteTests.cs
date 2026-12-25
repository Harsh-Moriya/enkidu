using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Tests;

namespace Enkidu.EndToEnd.Tests;

/// <summary>The program run as it is run on one computer to reach the service of another, with a stand-in for ssh.</summary>
public sealed class RemoteTests : IAsyncLifetime
{
    private readonly TemporaryHome _local = new();
    private readonly TemporaryHome _other = new();
    private readonly int _localPort = FreePort();
    private readonly int _otherPort = FreePort();
    private readonly string _log = Path.Combine(Path.GetTempPath(), $"enkidu-ssh-{Guid.NewGuid():N}.log");
    private readonly CancellationTokenSource _deadline =
        CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

    public ValueTask InitializeAsync()
    {
        _deadline.CancelAfter(TimeSpan.FromSeconds(90));
        foreach (var (home, port) in new[] { (_local, _localPort), (_other, _otherPort) })
        {
            Directory.CreateDirectory(home.Paths.Home);
            File.WriteAllText(home.Paths.ConfigFile, $"service:\n  port: {port}\n");
        }

        return ValueTask.CompletedTask;
    }

    // A service started over the stand-in is nobody's child here, so a failed test must hunt it down.
    public async ValueTask DisposeAsync()
    {
        foreach (var (home, port) in new[] { (_local, _localPort), (_other, _otherPort) })
        {
            if (await FindServiceAsync(home, port) is { } service)
            {
                using var process = Process.GetProcessById(service.ProcessId);
                process.Kill();
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }

        File.Delete(_log);
        _deadline.Dispose();
        _local.Dispose();
        _other.Dispose();
    }

    [Fact]
    public async Task Status_and_stop_reach_the_service_on_the_other_computer_and_the_tunnel_ends_with_each_command()
    {
        var status = await RunAsync(["--remote", "box", "status"]);

        var service = await FindServiceAsync(_other, _otherPort);
        Assert.Equal(0, status.ExitCode);
        Assert.NotNull(service);
        Assert.Contains($"service process {service.ProcessId}", status.Output);
        // What the service said over there, and nothing started here.
        Assert.Contains("Starting the enkidu service", status.Errors);
        Assert.False(File.Exists(_local.Paths.SecretsFile));
        Assert.Null(await FindServiceAsync(_local, _localPort));
        // No prompts that nothing could answer, one port forwarded to the service's, and closed again.
        var calls = File.ReadAllLines(_log);
        Assert.All(calls, call => Assert.Contains("-o BatchMode=yes", call));
        Assert.Contains(calls, call => call.EndsWith(" box enkidu remote-endpoint", StringComparison.Ordinal));
        var forward = Assert.Single(calls, call => call.Contains(" -L ", StringComparison.Ordinal));
        Assert.Contains($":127.0.0.1:{_otherPort} box", forward);
        Assert.False(await Listens(int.Parse(forward.Split(" -L 127.0.0.1:")[1].Split(':')[0])));

        var stop = await RunAsync(["--remote", "box", "stop"]);

        Assert.Equal(0, stop.ExitCode);
        Assert.StartsWith("The enkidu service on box has stopped.", stop.Output);
        Assert.Throws<ArgumentException>(() => Process.GetProcessById(service.ProcessId));
    }

    // A request still being answered keeps a stopping service alive after it has stopped listening.
    [Fact]
    public async Task Stop_over_there_waits_for_the_service_to_be_gone_not_only_for_it_to_stop_listening()
    {
        Assert.Equal(0, (await RunAsync(["--remote", "box", "status"])).ExitCode);
        var service = await FindServiceAsync(_other, _otherPort);
        Assert.NotNull(service);
        using var request = await StartARequestAsync(_other, _otherPort);

        var stop = await RunAsync(["--remote", "box", "stop"]);

        Assert.Equal(0, stop.ExitCode);
        Assert.StartsWith("The enkidu service on box has stopped.", stop.Output);
        Assert.Throws<ArgumentException>(() => Process.GetProcessById(service.ProcessId));
    }

    [Fact]
    public async Task Stop_does_not_start_a_service_over_there_to_stop_it()
    {
        var stop = await RunAsync(["--remote", "box", "stop"]);

        Assert.Equal(0, stop.ExitCode);
        Assert.StartsWith("The enkidu service on box is not running.", stop.Output);
        Assert.Null(await FindServiceAsync(_other, _otherPort));
        Assert.Contains(File.ReadAllLines(_log), call => call.EndsWith(" box enkidu remote-endpoint --no-start", StringComparison.Ordinal));
        Assert.DoesNotContain(File.ReadAllLines(_log), call => call.Contains(" -L ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_environment_names_the_other_computer_and_an_empty_remote_brings_back_this_one()
    {
        var through = await RunAsync(["status"], new Dictionary<string, string> { ["ENKIDU_REMOTE"] = "box" });
        var service = await FindServiceAsync(_other, _otherPort);
        var stop = await RunAsync(["--remote", "", "stop"], new Dictionary<string, string> { ["ENKIDU_REMOTE"] = "box" });

        Assert.Equal(0, through.ExitCode);
        Assert.NotNull(service);
        Assert.Contains($"service process {service.ProcessId}", through.Output);
        Assert.Equal(0, stop.ExitCode);
        Assert.StartsWith("The enkidu service is not running.", stop.Output);
        Assert.NotNull(await FindServiceAsync(_other, _otherPort));
        Assert.Equal(0, (await RunAsync(["--remote", "box", "stop"])).ExitCode);
    }

    [Fact]
    public async Task A_folder_for_a_space_is_left_as_typed_for_the_other_computer_to_make_sense_of()
    {
        var made = await RunAsync(["--remote", "box", "spaces", "new", "billing", "--description", "Invoices.", "--folder", "code"]);

        Assert.Equal(1, made.ExitCode);
        Assert.Contains("code", made.Errors);
        Assert.DoesNotContain(Path.GetDirectoryName(_local.Paths.Home)!, made.Errors);
        Assert.Equal(0, (await RunAsync(["--remote", "box", "stop"])).ExitCode);
    }

    [Fact]
    public async Task A_sign_in_added_from_here_is_kept_in_the_vault_of_the_other_computer()
    {
        var added = await RunAsync(
            ["--remote", "box", "vault", "add", "github", "--site", "https://github.com", "--username", "alice", "--password-stdin"],
            input: "correct-horse-battery\n");
        var listed = await RunAsync(["--remote", "box", "vault"]);

        Assert.Equal(0, added.ExitCode);
        Assert.Contains("github  https://github.com  alice", listed.Output);
        Assert.Contains("correct-horse-battery", File.ReadAllText(_other.Paths.VaultFile));
        Assert.False(File.Exists(_local.Paths.VaultFile));
        Assert.Equal(0, (await RunAsync(["--remote", "box", "stop"])).ExitCode);
    }

    [Theory]
    [InlineData("startup", "status")]
    [InlineData("serve")]
    public async Task What_works_on_this_computer_only_is_refused_before_ssh_is_run(params string[] command)
    {
        var refused = await RunAsync(["--remote", "box", .. command]);

        Assert.Equal(1, refused.ExitCode);
        Assert.Contains($"`enkidu {command[0]}` works on this computer only", refused.Errors);
        Assert.Contains("box", refused.Errors);
        Assert.False(File.Exists(_log));
    }

    [Fact]
    public async Task A_failing_ssh_is_reported_with_what_it_said()
    {
        var failed = await RunAsync(["--remote", "box", "status"], new Dictionary<string, string> { ["STUB_SSH_FAIL"] = "box: Permission denied (publickey)." });

        Assert.Equal(1, failed.ExitCode);
        Assert.Contains("ssh to box failed with exit code 255. box: Permission denied (publickey).", failed.Errors);
    }

    [Fact]
    public async Task A_program_that_is_not_there_is_reported_with_the_way_to_say_where_it_is()
    {
        var missing = await RunAsync(["--remote", "box", "--remote-program", "~/nowhere/enkidu", "status"]);
        var found = await RunAsync(
            ["--remote", "box", "--remote-program", "~/enkidu/enkidu", "status"],
            new Dictionary<string, string> { ["STUB_SSH_PROGRAM"] = "~/enkidu/enkidu" });

        Assert.Equal(1, missing.ExitCode);
        Assert.Contains("enkidu was not found on box", missing.Errors);
        Assert.Contains("--remote-program", missing.Errors);
        Assert.Equal(0, found.ExitCode);
        Assert.Equal(0, (await RunAsync(
            ["--remote", "box", "--remote-program", "~/enkidu/enkidu", "stop"],
            new Dictionary<string, string> { ["STUB_SSH_PROGRAM"] = "~/enkidu/enkidu" })).ExitCode);
    }

    [Fact]
    public async Task A_program_nobody_named_is_looked_for_where_the_install_script_puts_it()
    {
        var installed = await RunAsync(
            ["--remote", "box", "status"], new Dictionary<string, string> { ["STUB_SSH_PROGRAM"] = "~/.local/bin/enkidu" });
        var nowhere = await RunAsync(["--remote", "box", "status"], new Dictionary<string, string> { ["STUB_SSH_PROGRAM"] = "~/elsewhere/enkidu" });
        var named = await RunAsync(
            ["--remote", "box", "--remote-program", "~/nowhere/enkidu", "status"],
            new Dictionary<string, string> { ["STUB_SSH_PROGRAM"] = "~/.local/bin/enkidu" });

        Assert.Equal(0, installed.ExitCode);
        Assert.Equal(0, (await RunAsync(["--remote", "box", "stop"], new Dictionary<string, string> { ["STUB_SSH_PROGRAM"] = "~/.local/bin/enkidu" })).ExitCode);
        Assert.Equal(1, nowhere.ExitCode);
        Assert.Contains("enkidu was not found on box, on the path or at ~/.local/bin/enkidu.", nowhere.Errors);
        // A program that was named is the one asked for, with no guess made for it.
        Assert.Equal(1, named.ExitCode);
        Assert.DoesNotContain(".local", named.Errors);
        var calls = File.ReadAllLines(_log);
        Assert.Contains(calls, call => call.Contains(" box enkidu remote-endpoint", StringComparison.Ordinal));
        Assert.Contains(calls, call => call.Contains(" box ~/.local/bin/enkidu remote-endpoint", StringComparison.Ordinal));
        Assert.DoesNotContain(calls, call => call.Contains(" box ~/nowhere/enkidu remote-endpoint", StringComparison.Ordinal) && call.Contains(".local", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("--remote=-oProxyCommand=calc", "is not something ssh can reach")]
    [InlineData("--remote=two words", "is not something ssh can reach")]
    [InlineData("--remote=-v", "is not something ssh can reach")]
    [InlineData("--remote-program=enkidu;reboot", "is not a plain path")]
    [InlineData("--remote-program=$(reboot)", "is not a plain path")]
    public async Task What_could_be_taken_for_an_ssh_option_or_a_shell_command_is_refused(string option, string said)
    {
        var refused = await RunAsync(option.StartsWith("--remote-program", StringComparison.Ordinal)
            ? ["--remote", "box", option, "status"]
            : [option, "status"]);

        Assert.Equal(1, refused.ExitCode);
        Assert.Contains(said, refused.Errors);
        Assert.False(File.Exists(_log));
    }

    [Fact]
    public async Task A_remote_option_without_a_value_is_reported_like_any_other_missing_value()
    {
        var run = await RunAsync(["status", "--remote"]);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("--remote", run.Errors);
        Assert.DoesNotContain("Unhandled exception", run.Errors);
        Assert.False(File.Exists(_log));
    }

    [Fact]
    public async Task A_backup_of_the_other_computer_is_saved_here_and_restored_into_a_home_that_no_service_uses()
    {
        var root = Path.GetDirectoryName(_local.Paths.Home)!;
        var folder = Directory.CreateDirectory(Path.Combine(root, "saved")).FullName;
        var fresh = new Dictionary<string, string> { ["ENKIDU_HOME"] = Path.Combine(root, "fresh-home") };

        var backup = await RunAsync(["--remote", "box", "backup", "--output", folder]);

        var saved = Assert.Single(Directory.GetFiles(folder, "enkidu-backup-*.zip"));
        Assert.Equal(0, backup.ExitCode);
        Assert.Contains($"Saved {saved} (", backup.Output);
        using (var archive = ZipFile.OpenRead(saved))
        {
            Assert.NotNull(archive.GetEntry("agents/enkidu/AGENT.md"));
            Assert.NotNull(archive.GetEntry("state/enkidu.db"));
        }

        // The service over there is running, so its home folder cannot be restored into, and the PC's is not its home.
        var service = await FindServiceAsync(_other, _otherPort);
        var busy = await RunAsync(["restore", saved], new Dictionary<string, string> { ["ENKIDU_HOME"] = _other.Paths.Home });
        var refused = await RunAsync(["--remote", "box", "restore", saved]);
        var restored = await RunAsync(["restore", saved], fresh);
        var again = await RunAsync(["restore", saved], fresh);
        var replaced = await RunAsync(["restore", saved, "--replace"], fresh);

        Assert.NotNull(service);
        Assert.Equal(1, busy.ExitCode);
        Assert.Contains("A service is using", busy.Errors);
        Assert.Equal(1, refused.ExitCode);
        Assert.Contains("works on this computer only", refused.Errors);
        Assert.Equal(0, restored.ExitCode);
        Assert.Contains($"Restored ", restored.Output);
        Assert.True(File.Exists(Path.Combine(fresh["ENKIDU_HOME"], "agents", "enkidu", "AGENT.md")));
        Assert.Equal(1, again.ExitCode);
        Assert.Contains("already holds data", again.Errors);
        Assert.Equal(0, replaced.ExitCode);
        Assert.Contains("-before-restore-", replaced.Output);
        Assert.Equal(0, (await RunAsync(["--remote", "box", "stop"])).ExitCode);
    }

    [Fact]
    public async Task Remote_endpoint_tells_where_the_service_is_and_does_not_start_one_when_told_not_to()
    {
        var none = await RunAsync(["remote-endpoint", "--no-start"]);
        var started = await RunAsync(["remote-endpoint"]);

        Assert.Equal(0, none.ExitCode);
        Assert.Equal("", none.Output);
        Assert.Equal(0, started.ExitCode);
        using var line = JsonDocument.Parse(Assert.Single(started.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)));
        Assert.Equal(_localPort, line.RootElement.GetProperty("port").GetInt32());
        Assert.Equal(new Secrets(_local.Paths, _ => null).Find(Secrets.ApiTokenName), line.RootElement.GetProperty("token").GetString());
        Assert.Equal(0, (await RunAsync(["stop"])).ExitCode);
    }

    private async Task<(int ExitCode, string Output, string Errors)> RunAsync(
        string[] arguments, IReadOnlyDictionary<string, string>? environment = null, string input = "")
    {
        var start = EnkiduExecutable.StartInfo(arguments);
        start.WorkingDirectory = Path.GetDirectoryName(_local.Paths.Home)!;
        start.Environment["ENKIDU_HOME"] = _local.Paths.Home;
        start.Environment["ENKIDU_CONFIG_DIR"] = _local.Paths.ConfigDirectory;
        start.Environment.Remove(Secrets.ApiTokenName);
        start.Environment.Remove("ENKIDU_REMOTE");
        start.Environment.Remove("ENKIDU_REMOTE_PROGRAM");
        // The stand-in is the first ssh there is.
        start.Environment["PATH"] = AppContext.BaseDirectory + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        start.Environment["STUB_SSH_ENKIDU"] = EnkiduExecutable.FilePath;
        start.Environment["STUB_SSH_HOME"] = _other.Paths.Home;
        start.Environment["STUB_SSH_CONFIG"] = _other.Paths.ConfigDirectory;
        start.Environment["STUB_SSH_LOG"] = _log;
        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            start.Environment[name] = value;
        }

        start.RedirectStandardInput = true;
        start.StandardOutputEncoding = Encoding.UTF8;
        using var process = Process.Start(start)!;
        try
        {
            await process.StandardInput.WriteAsync(input);
            process.StandardInput.Close();
            // Reading to the end also shows that nothing left running holds a pipe open.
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

    private static async Task<ServiceStatus?> FindServiceAsync(TemporaryHome home, int port)
    {
        if (!File.Exists(home.Paths.SecretsFile))
        {
            return null;
        }

        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        client.DefaultRequestHeaders.Authorization = new("Bearer", new Secrets(home.Paths, _ => null).Find(Secrets.ApiTokenName));
        try
        {
            return await client.GetFromJsonAsync<ServiceStatus>(ApiV1.Status);
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    // A request whose body never comes, which the service is reading once it says to go on. It gives up on it after some seconds.
    private async Task<TcpClient> StartARequestAsync(TemporaryHome home, int port)
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, _deadline.Token);
        var stream = client.GetStream();
        var token = new Secrets(home.Paths, _ => null).Find(Secrets.ApiTokenName);
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"POST {ApiV1.Conversations} HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nAuthorization: Bearer {token}\r\n" +
            "Content-Type: application/json\r\nContent-Length: 2\r\nExpect: 100-continue\r\n\r\n"), _deadline.Token);
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        Assert.Equal("HTTP/1.1 100 Continue", await reader.ReadLineAsync(_deadline.Token));
        return client;
    }

    private static async Task<bool> Listens(int port)
    {
        using var client = new TcpClient();
        try
        {
            await client.ConnectAsync(IPAddress.Loopback, port);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
