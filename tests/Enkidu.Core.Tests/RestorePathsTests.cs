using System.IO.Compression;
using System.Text.Json;
using Dapper;
using Enkidu.Core.Backup;
using Enkidu.Core.Storage;

namespace Enkidu.Core.Tests;

/// <summary>A backup taken on one computer, restored where the home folders have other names.</summary>
public sealed class RestorePathsTests : IDisposable
{
    private readonly TemporaryStore _old = new();
    private readonly TemporaryHome _new = new();
    private readonly string _archive;

    // The users' own folders, which are not Enkidu's.
    private string OldUser => Path.GetDirectoryName(_old.Paths.Home)!;

    private string NewUser => Path.Combine(Path.GetDirectoryName(_new.Paths.Home)!, "enkidu");

    public RestorePathsTests()
    {
        _archive = Path.Combine(Path.GetDirectoryName(_old.Paths.Home)!, "backup.zip");
        Directory.CreateDirectory(NewUser);
    }

    public void Dispose()
    {
        _old.Dispose();
        _new.Dispose();
    }

    [Fact]
    public void Folders_of_the_old_computer_are_named_as_this_ones_are_and_the_rest_are_listed()
    {
        var chatFolder = Path.Combine(_old.Paths.Home, "files", "chat");
        var elsewhere = Path.Combine(Path.GetDirectoryName(OldUser)!, "elsewhere");
        // The old name in the middle of a longer one is another folder.
        var within = "/mnt" + OldUser;
        foreach (var folder in new[] { chatFolder, OldUser, OldUser + "-other", within, elsewhere })
        {
            _old.Conversations.Create(spaceId: null, folder);
        }

        _old.Conversations.Create(spaceId: null);
        var browser = Path.Combine(_old.Paths.Home, "files", ".browser");
        Put("files/chat/note.txt", $"the old folder was {OldUser}");
        Put("mcp.yaml", $"servers:\n  browser:\n    args: [--output-dir, {browser}]\n    folders: ['{browser}']\n");
        Put("spaces/blog/mcp.yaml", $"servers:\n  files:\n    command: serve\n    args: [\"{Path.Combine(OldUser, "posts")}\"]\n");
        Put("spaces/blog/SPACE.md", $"---\nid: 01a2c06a-0fc0-7ea4-bf41-191a36de4908\nname: blog\ndescription: Posts.\nworking_folder: {Path.Combine(OldUser, "posts")}\n---\nWrite in {OldUser} and no other.\n");
        Put("config.yaml", $"chats:\n  working_folder: '{chatFolder}'\n");

        var restored = Move();

        Assert.False(restored.FromAnotherSystem);
        var newChatFolder = Path.Combine(_new.Paths.Home, "files", "chat");
        Assert.Equal(
            new[] { newChatFolder, NewUser, OldUser + "-other", within, elsewhere }.Order(),
            Folders().Order());
        var newBrowser = Path.Combine(_new.Paths.Home, "files", ".browser");
        Assert.Equal($"servers:\n  browser:\n    args: [--output-dir, {newBrowser}]\n    folders: ['{newBrowser}']\n", Read("mcp.yaml"));
        Assert.Contains($"\"{Path.Combine(NewUser, "posts")}\"", Read("spaces/blog/mcp.yaml"));
        // Only the setting is changed: what was written for a model to read stays as it was.
        Assert.Equal($"---\nid: 01a2c06a-0fc0-7ea4-bf41-191a36de4908\nname: blog\ndescription: Posts.\nworking_folder: {Path.Combine(NewUser, "posts")}\n---\nWrite in {OldUser} and no other.\n", Read("spaces/blog/SPACE.md"));
        Assert.Equal($"the old folder was {OldUser}", Read("files/chat/note.txt"));
        Assert.Contains(newChatFolder, Read("config.yaml"));
        Assert.Equal(
            new[] { OldUser + "-other", within, elsewhere, Path.Combine(NewUser, "posts") }.Order(),
            restored.Missing.Order());
    }

    // A backup made before the folders were noted is put back as it is.
    [Fact]
    public void A_backup_that_does_not_say_where_it_was_made_changes_no_path()
    {
        _old.Conversations.Create(spaceId: null, OldUser);
        using (var file = File.Create(_archive))
        {
            HomeBackup.Write(file, _old.Paths, _old.Database, TimeProvider.System, CancellationToken.None, OldUser);
        }

        Manifest(new { Format = 1, Version = "1.3.0", Schema = Database.SchemaVersion, CreatedAt = DateTimeOffset.UnixEpoch });

        var restored = HomeBackup.Restore(_new.Paths, _archive, replace: false, TimeProvider.System, NewUser);

        Assert.False(restored.FromAnotherSystem);
        Assert.Equal([OldUser], Folders());
    }

    // A folder of Windows has no name on Linux, nor the other way.
    [Fact]
    public void A_backup_from_the_other_kind_of_computer_changes_no_path_and_says_so()
    {
        var user = OperatingSystem.IsWindows() ? "/home/harsh" : @"C:\Users\harsh";
        var chat = user + (OperatingSystem.IsWindows() ? "/posts" : @"\posts");
        _old.Conversations.Create(spaceId: null, chat);
        using (var file = File.Create(_archive))
        {
            HomeBackup.Write(file, _old.Paths, _old.Database, TimeProvider.System, CancellationToken.None, OldUser);
        }

        Manifest(new BackupManifest(
            1, "1.4.0", Database.SchemaVersion, DateTimeOffset.UnixEpoch, user + (OperatingSystem.IsWindows() ? "/.enkidu" : @"\.enkidu"), user));

        var restored = HomeBackup.Restore(_new.Paths, _archive, replace: false, TimeProvider.System, NewUser);

        Assert.True(restored.FromAnotherSystem);
        Assert.Equal([chat], Folders());
        Assert.Equal([chat], restored.Missing);
    }

    private void Manifest(object manifest)
    {
        using var archive = ZipFile.Open(_archive, ZipArchiveMode.Update);
        archive.GetEntry(HomeBackup.ManifestName)!.Delete();
        using var writer = archive.CreateEntry(HomeBackup.ManifestName).Open();
        JsonSerializer.Serialize(writer, manifest, manifest.GetType());
    }

    private RestoreResult Move()
    {
        using (var file = File.Create(_archive))
        {
            HomeBackup.Write(file, _old.Paths, _old.Database, TimeProvider.System, CancellationToken.None, OldUser);
        }

        return HomeBackup.Restore(_new.Paths, _archive, replace: false, TimeProvider.System, NewUser);
    }

    private string[] Folders()
    {
        using var database = new Database(_new.Paths.DatabaseFile);
        using var connection = database.Open();
        return [.. connection.Query<string>("SELECT working_dir FROM conversations WHERE working_dir IS NOT NULL")];
    }

    private void Put(string relative, string text)
    {
        var path = Path.Combine(_old.Paths.Home, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private string Read(string relative) =>
        File.ReadAllText(Path.Combine(_new.Paths.Home, relative.Replace('/', Path.DirectorySeparatorChar)));
}
