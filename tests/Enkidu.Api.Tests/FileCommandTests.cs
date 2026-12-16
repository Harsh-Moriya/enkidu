using System.CommandLine;
using Enkidu.Cli;
using Enkidu.Contracts;

namespace Enkidu.Api.Tests;

public sealed class FileCommandTests : IAsyncLifetime
{
    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.CreateCustomTimeZone("tokyo", TimeSpan.FromHours(9), "Tokyo", "Tokyo");

    private readonly ApiTestHost _host = new();
    private readonly List<string> _opened = [];

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync() => await _host.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    // ##### The listing #####

    [Fact]
    public void A_file_is_listed_with_its_size_state_description_and_where_it_came_from()
    {
        var chat = Guid.Parse("00000000-0000-7000-8000-00000000abcd");
        var made = File("files/report/q3.md", 2048, description: "The Q3 report.") with { ConversationId = chat, ConversationTitle = "Q3 numbers" };
        var byTask = File("files/digest/a.txt", 12) with { Task = "digest", ConversationId = chat };
        var byHand = File("files/b.txt", 3) with { State = FileStates.Missing };
        var untitled = File("files/c.txt", 5 * 1024 * 1024) with { ConversationId = chat };

        Assert.Equal(
            [
                "0000abcd  1970-01-01 09:00      2 KB  files/report/q3.md  The Q3 report.  [chat: Q3 numbers]",
                "0000abcd  1970-01-01 09:00      12 B  files/digest/a.txt  [task digest]",
                "0000abcd  1970-01-01 09:00       3 B  files/b.txt (missing)",
                "0000abcd  1970-01-01 09:00      5 MB  files/c.txt  [chat 0000abcd]",
            ],
            FileListing.Lines(new AgentFileList([made, byTask, byHand, untitled]), Tokyo));
    }

    [Fact]
    public void Without_files_the_listing_says_how_a_file_gets_there()
    {
        Assert.StartsWith("There are no files.", Assert.Single(FileListing.Lines(new AgentFileList([]), Tokyo)));
    }

    [Fact]
    public void Names_and_descriptions_are_listed_without_what_would_steer_the_terminal()
    {
        var file = File("files/bad\u001b[2J.txt", 1, description: "Steers\u001b]0;owned\u0007 things");

        var line = Assert.Single(FileListing.Lines(new AgentFileList([file]), Tokyo));

        Assert.DoesNotContain('\u001b', line);
        Assert.DoesNotContain('\u0007', line);
    }

    [Fact]
    public void A_file_too_big_to_be_hashed_is_shown_without_an_empty_hash()
    {
        var details = FileListing.Details(File("files/dump.bin", 70_000_000) with { Sha256 = "" }, Tokyo).ToList();

        Assert.Contains("not hashed (too big)", details[2]);
        Assert.DoesNotContain("sha256", details[2]);
    }

    [Fact]
    public void Only_a_file_that_is_not_a_program_or_a_script_is_opened()
    {
        Assert.All(["a.exe", "b.BAT", "c.ps1", "d.sh", "e.lnk", "f.js", "g.py", "h.cmd", "i.desktop"], name => Assert.True(FileOpener.RunsAsProgram(name), name));
        Assert.All(["a.txt", "b.md", "c.pdf", "d.png", "e.csv", "f.docx", "noextension"], name => Assert.False(FileOpener.RunsAsProgram(name), name));
    }

    // ##### The commands #####

    [Fact]
    public async Task A_file_is_shown_by_its_path_with_or_without_files_and_by_the_end_of_its_id()
    {
        Put("files/report/q3.md", "# Q3\n");
        var file = Assert.Single((await ListAsync()).Items);

        var byPath = await RunAsync("show", "files/report/q3.md");
        var short_ = await RunAsync("show", "report/q3.md");
        var byId = await RunAsync("show", file.Id.ToString("N")[^8..]);

        Assert.Equal(0, byPath.ExitCode);
        Assert.Contains("files/report/q3.md", byPath.Output);
        Assert.Contains($"Id {file.Id}", byPath.Output);
        Assert.Contains("text/markdown, 5 B, sha256 ", byPath.Output);
        Assert.Equal(byPath.Output, short_.Output);
        Assert.Equal(byPath.Output, byId.Output);
    }

    [Fact]
    public async Task A_bare_name_finds_a_file_when_only_one_has_it_and_is_refused_as_a_path_when_two_do()
    {
        Put("files/one/report.md", "1");
        Put("files/two/report.md", "2");
        Put("files/two/unique.md", "3");

        var unique = await RunAsync("show", "unique.md");
        var twice = await Assert.ThrowsAsync<ServiceException>(() => RunAsync("show", "report.md"));

        Assert.Contains("files/two/unique.md", unique.Output);
        Assert.StartsWith("No file has the path or the id ending report.md.", twice.Message);
    }

    [Fact]
    public async Task A_file_that_is_not_there_is_said_not_to_be()
    {
        var failure = await Assert.ThrowsAsync<ServiceException>(() => RunAsync("show", "nothing/here.txt"));

        Assert.StartsWith("No file has the path or the id ending nothing/here.txt.", failure.Message);
    }

    [Fact]
    public async Task A_file_is_renamed_moved_and_described_and_its_row_and_file_follow()
    {
        var path = Put("files/a.txt", "a");

        var renamed = await RunAsync("rename", "a.txt", "b.txt");
        var moved = await RunAsync("rename", "b.txt", "deep/c.txt");
        var described = await RunAsync("describe", "deep/c.txt", "The third one.");
        var cleared = await RunAsync("describe", "deep/c.txt", "");

        Assert.Equal(["Now files/b.txt.\n", "Now files/deep/c.txt.\n", "Described files/deep/c.txt.\n", "Took the description of files/deep/c.txt away.\n"],
            [renamed.Output, moved.Output, described.Output, cleared.Output]);
        Assert.False(System.IO.File.Exists(path));
        Assert.True(System.IO.File.Exists(Path.Combine(_host.Paths.FilesDirectory, "deep", "c.txt")));
        Assert.Null(Assert.Single((await ListAsync()).Items).Description);
    }

    [Fact]
    public async Task A_move_out_of_the_files_folder_is_refused_with_the_reason()
    {
        Put("files/a.txt", "a");

        var failure = await Assert.ThrowsAsync<ServiceException>(() => RunAsync("rename", "a.txt", "../../out.txt"));

        Assert.Contains("is not a name a file can have", failure.Message);
        Assert.True(System.IO.File.Exists(Path.Combine(_host.Paths.FilesDirectory, "a.txt")));
    }

    [Fact]
    public async Task A_file_is_removed_into_removed_with_yes_and_not_without_anyone_to_ask()
    {
        var path = Put("files/a.txt", "keep");

        var refused = await Assert.ThrowsAsync<ServiceException>(() => RunAsync("remove", "a.txt"));
        Assert.True(System.IO.File.Exists(path));
        var removed = await RunAsync("remove", "a.txt", "--yes");

        Assert.Contains("Removing asks first", refused.Message);
        Assert.StartsWith("Moved files/a.txt to files/removed/a-", removed.Output);
        Assert.False(System.IO.File.Exists(path));
        Assert.Empty((await ListAsync()).Items);
    }

    [Fact]
    public async Task A_file_is_handed_to_the_systems_program_by_its_full_path()
    {
        var path = Put("files/notes.txt", "x");

        var opened = await RunAsync("open", "notes.txt");

        Assert.Equal("Opened files/notes.txt.\n", opened.Output);
        Assert.Equal([path], _opened);
    }

    [Fact]
    public async Task A_file_on_another_computer_is_opened_from_a_copy_made_here()
    {
        var original = Put("files/notes.txt", "kept over there");
        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));
        var found = (await service.ListFilesAsync(Cancellation)).Items.Single();

        var said = await FileCommands.OpenAsync(service, found, remote: true, _opened.Add);

        var copy = Assert.Single(_opened);
        try
        {
            Assert.NotEqual(original, copy);
            Assert.Equal("notes.txt", Path.GetFileName(copy));
            Assert.Equal("kept over there", System.IO.File.ReadAllText(copy));
            Assert.Equal($"Opened a copy of files/notes.txt at {copy}. Changes to it do not go back.", said);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(copy)!, recursive: true);
        }
    }

    [Fact]
    public async Task A_program_on_another_computer_is_not_copied_here_to_be_opened()
    {
        Put("files/run.bat", "echo hi");
        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));
        var found = (await service.ListFilesAsync(Cancellation)).Items.Single();

        var refused = await Assert.ThrowsAsync<ServiceException>(() => FileCommands.OpenAsync(service, found, remote: true, _opened.Add));

        Assert.Contains("opening it would run it", refused.Message);
        Assert.Empty(_opened);
    }

    [Fact]
    public async Task A_program_a_missing_file_and_a_removed_file_are_not_opened()
    {
        Put("files/run.bat", "echo hi");
        var gone = Put("files/gone.txt", "x");
        var removed = Put("files/old.txt", "x");
        await ListAsync();
        System.IO.File.Delete(gone);
        await RunAsync("remove", "old.txt", "--yes");

        var program = await Assert.ThrowsAsync<ServiceException>(() => RunAsync("open", "run.bat"));
        var missing = await Assert.ThrowsAsync<ServiceException>(() => RunAsync("open", "gone.txt"));
        var removedFile = await Assert.ThrowsAsync<ServiceException>(() => RunAsync("open", "old.txt"));

        Assert.Contains("opening it would run it", program.Message);
        Assert.Contains("is missing, so there is nothing to open", missing.Message);
        Assert.Contains("No file has the path", removedFile.Message);
        Assert.Empty(_opened);
        Assert.False(System.IO.File.Exists(removed));
    }

    // ##### The list's filters #####

    [Fact]
    public async Task The_filters_name_a_space_a_task_and_a_state_and_an_unknown_one_is_refused()
    {
        var space = Guid.CreateVersion7();
        Directory.CreateDirectory(Path.Combine(_host.Paths.SpacesDirectory, "billing"));
        System.IO.File.WriteAllText(
            Path.Combine(_host.Paths.SpacesDirectory, "billing", "SPACE.md"), $"---\nid: {space}\nname: billing\ndescription: Bills.\n---\n");
        var task = Guid.CreateVersion7();
        Directory.CreateDirectory(_host.Paths.TasksDirectory);
        System.IO.File.WriteAllText(Path.Combine(_host.Paths.TasksDirectory, "digest.md"), $"---\nid: {task}\nname: digest\ntitle: Digest\n---\nGather.");
        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));

        Assert.Equal("", await FileCommands.QueryAsync(service, null, null, null));
        Assert.Equal($"?spaceId={space}&taskId={task}&state=missing", await FileCommands.QueryAsync(service, "billing", "digest", "missing"));
        await Assert.ThrowsAsync<ServiceException>(() => FileCommands.QueryAsync(service, "nowhere", null, null));
        var unknownTask = await Assert.ThrowsAsync<ServiceException>(() => FileCommands.QueryAsync(service, null, "nothing", null));
        Assert.Contains("There is no task named nothing.", unknownTask.Message);
    }

    // ##### Helpers #####

    private static AgentFile File(string path, long size, string? description = null) => new(
        Guid.Parse("00000000-0000-7000-8000-00000000abcd"), path, Path.GetFileName(path), description, "text/plain", size, "h", FileStates.Present,
        DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

    private string Put(string relative, string text)
    {
        var path = Path.Combine(_host.Paths.Home, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, text);
        return path;
    }

    private async Task<AgentFileList> ListAsync()
    {
        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));
        return await service.ListFilesAsync(Cancellation);
    }

    private async Task<(string Output, int ExitCode)> RunAsync(params string[] arguments)
    {
        var installation = new Installation(
            () => new ServiceEndpoint(_host.Service.Address, _host.Token), new Dictionary<string, string>(), "logs");
        var output = new StringWriter { NewLine = "\n" };
        var group = new Command("files");
        FileCommands.Add(group, installation, () => output, _opened.Add);
        var exitCode = await new RootCommand { group }.Parse(["files", .. arguments]).InvokeAsync(
            new InvocationConfiguration { EnableDefaultExceptionHandler = false }, Cancellation);
        return (output.ToString(), exitCode);
    }
}
