using System.CommandLine;
using System.CommandLine.Invocation;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Enkidu.Cli;
using Enkidu.Contracts;
using Enkidu.Core.Backup;
using Enkidu.Core.Storage;

namespace Enkidu.Api.Tests;

public sealed class BackupTests : IAsyncLifetime
{
    private static readonly DateTime Moment = new(2026, 12, 16, 9, 30, 5);

    private readonly ApiTestHost _host = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("enkidu-backup-").FullName;

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    // ##### The endpoint #####

    [Fact]
    public async Task A_backup_is_streamed_as_a_named_zip_of_the_home_folder()
    {
        await _host.StartAsync();
        Directory.CreateDirectory(Path.Combine(_host.Paths.Home, "files"));
        File.WriteAllText(Path.Combine(_host.Paths.Home, "files", "notes.txt"), "kept");

        using var response = await _host.Client.GetAsync(ApiV1.Backup, Cancellation);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);
        Assert.Matches(@"^enkidu-backup-\d{8}-\d{6}\.zip$", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        using var archive = new ZipArchive(await response.Content.ReadAsStreamAsync(Cancellation));
        var names = archive.Entries.Select(entry => entry.FullName).ToArray();
        Assert.Equal(HomeBackup.ManifestName, names[0]);
        Assert.Contains("files/notes.txt", names);
        Assert.Contains("state/enkidu.db", names);
        Assert.DoesNotContain(names, name => name.StartsWith("state/logs", StringComparison.Ordinal) || name == "state/service.lock");
        using var manifest = JsonDocument.Parse(archive.GetEntry(HomeBackup.ManifestName)!.Open());
        Assert.Equal(Database.SchemaVersion, manifest.RootElement.GetProperty("Schema").GetInt32());
    }

    [Fact]
    public async Task A_backup_needs_the_token_like_everything_else()
    {
        await _host.StartAsync();
        using var anonymous = new HttpClient { BaseAddress = _host.Service.Address };

        using var response = await anonymous.GetAsync(ApiV1.Backup, Cancellation);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ##### enkidu backup #####

    [Fact]
    public async Task The_command_saves_the_zip_in_the_folder_named_by_the_time_and_says_what_is_not_in_it()
    {
        await _host.StartAsync();

        var saved = await RunAsync("backup", "--output", _folder);

        var target = Path.Combine(_folder, "enkidu-backup-20261216-093005.zip");
        Assert.Equal(0, saved.ExitCode);
        Assert.Matches($@"^Saved {System.Text.RegularExpressions.Regex.Escape(target)} \(\d[\d.]* [KM]?B\)\. Keys are not in it\.", saved.Output);
        using var archive = ZipFile.OpenRead(target);
        Assert.NotNull(archive.GetEntry(HomeBackup.ManifestName));
        Assert.Equal([target], Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task An_existing_file_is_not_replaced_and_a_service_that_refuses_leaves_no_file()
    {
        await _host.StartAsync();
        var taken = Path.Combine(_folder, "mine.zip");
        File.WriteAllText(taken, "mine");

        var refused = await Assert.ThrowsAsync<ServiceException>(() => RunAsync("backup", "--output", taken));
        var denied = await Assert.ThrowsAsync<ServiceException>(() => RunAsync(["backup", "--output", Path.Combine(_folder, "new.zip")], token: "wrong"));

        Assert.Contains("already exists", refused.Message);
        Assert.Equal("mine", File.ReadAllText(taken));
        Assert.NotNull(denied);
        Assert.Equal([taken], Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task A_download_that_ends_before_the_whole_zip_is_here_leaves_no_file_that_looks_whole()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var address = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}");
        var serving = Task.Run(async () =>
        {
            // The probe for the service, and then a zip that stops after ten of its thousand bytes.
            for (var requests = 0; requests < 2; requests++)
            {
                using var connection = await listener.AcceptTcpClientAsync(Cancellation);
                var stream = connection.GetStream();
                var asked = System.Text.Encoding.ASCII.GetString(new byte[4096], 0, await stream.ReadAsync(new byte[4096], Cancellation));
                var status = JsonSerializer.Serialize(new { version = ProductVersion.Current, apiVersion = ApiV1.Version, processId = 1 });
                var response = requests == 0
                    ? $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {status.Length}\r\nConnection: close\r\n\r\n{status}"
                    : "HTTP/1.1 200 OK\r\nContent-Type: application/zip\r\nContent-Length: 1000\r\nConnection: close\r\n\r\n0123456789";
                await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(response), Cancellation);
            }
        }, Cancellation);
        var target = Path.Combine(_folder, "cut.zip");

        var stopped = await Assert.ThrowsAsync<ServiceException>(() => RunAsync(["backup", "--output", target], address: address));

        await serving;
        Assert.Contains("nothing was saved", stopped.Message);
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task A_file_the_service_cannot_read_ends_the_backup_with_no_file_and_a_reason()
    {
        await _host.StartAsync();
        var locked = Path.Combine(_host.Paths.Home, "locked.txt");
        File.WriteAllText(locked, "held");
        // Refused to a second reader on every system, which is what a file without permission is to the backup.
        using var held = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None);
        var target = Path.Combine(_folder, "never.zip");

        var stopped = await Assert.ThrowsAsync<ServiceException>(() => RunAsync(["backup", "--output", target]));

        Assert.Contains("nothing was saved", stopped.Message);
        Assert.Empty(Directory.GetFiles(_folder));
    }

    // ##### enkidu restore #####

    [Fact]
    public async Task Restore_hands_the_executable_the_full_path_and_says_what_was_done()
    {
        var asked = new List<(string Path, bool Replace, bool IfUnused)>();
        var outcome = new RestoreOutcome("/home/enkidu/.enkidu", 41, "0.1.0", new DateTimeOffset(2026, 12, 1, 8, 5, 0, TimeSpan.Zero), "/home/enkidu/.enkidu-before-restore-1");

        var said = await RunAsync(
            ["restore", "kept.zip", "--replace"], restore: request =>
            {
                asked.Add((request.Archive, request.Replace, request.IfUnused));
                return outcome;
            });

        Assert.Equal([(Path.GetFullPath("kept.zip"), true, false)], asked);
        Assert.Equal(
            "Restored 41 files into /home/enkidu/.enkidu, from a backup made by enkidu 0.1.0 on 2026-12-01 08:05 UTC.\n"
            + "What was there is now /home/enkidu/.enkidu-before-restore-1. Delete it once you no longer need it.\n"
            + "Keys are not in a backup: store them again with `enkidu providers add`. The service starts with your next enkidu command.\n",
            said.Output);
    }

    [Fact]
    public async Task Restore_names_the_folders_that_did_not_come_over()
    {
        var missing = Enumerable.Range(1, 12).Select(number => $"/srv/project-{number:00}").ToList();
        var outcome = new RestoreOutcome(
            "/home/enkidu/.enkidu", 41, "0.1.0", DateTimeOffset.UnixEpoch, SetAside: null, FromAnotherSystem: true, Missing: missing);

        var said = await RunAsync(["restore", "kept.zip"], restore: _ => outcome);

        Assert.Contains("Windows and Linux name folders differently, so no folder setting was changed.\n", said.Output);
        Assert.Contains("Not on this computer, though chats or settings name them:\n  /srv/project-01\n", said.Output);
        Assert.Contains("  /srv/project-10\n  and 2 more.\n", said.Output);
        Assert.DoesNotContain("project-11", said.Output);
    }

    [Fact]
    public async Task Restore_is_for_this_computer_only()
    {
        var asked = false;

        var remote = await Assert.ThrowsAsync<ServiceException>(() => RunAsync(
            ["restore", "kept.zip"], remote: new RemoteTarget("box", "enkidu"), restore: _ =>
            {
                asked = true;
                throw new InvalidOperationException();
            }));
        var none = await Assert.ThrowsAsync<ServiceException>(() => RunAsync("restore", "kept.zip"));

        Assert.Contains("`enkidu restore` works on this computer only", remote.Message);
        Assert.False(asked);
        Assert.Contains("cannot restore", none.Message);
    }

    private Task<(string Output, int ExitCode)> RunAsync(params string[] arguments) => RunAsync(arguments, token: null);

    private async Task<(string Output, int ExitCode)> RunAsync(
        string[] arguments, string? token = null, RemoteTarget? remote = null, Func<RestoreRequest, RestoreOutcome>? restore = null, Uri? address = null)
    {
        var installation = new Installation(
            () => new ServiceEndpoint(address ?? _host.Service?.Address ?? new Uri("http://127.0.0.1:1"), token ?? _host.Token),
            new Dictionary<string, string>(),
            "logs",
            remote,
            restore);
        var output = new StringWriter { NewLine = "\n" };
        var root = new RootCommand { BackupCommands.Backup(installation, () => Moment, () => output), BackupCommands.Restore(installation, () => output, new ProviderTerminal(TextReader.Null, null, () => null)) };
        var exitCode = await root.Parse(arguments).InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, Cancellation);
        return (output.ToString(), exitCode);
    }
}
