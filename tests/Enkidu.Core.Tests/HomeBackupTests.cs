using System.IO.Compression;
using System.Text.Json;
using Dapper;
using Enkidu.Core.Backup;
using Enkidu.Core.Storage;
using Microsoft.Data.Sqlite;

namespace Enkidu.Core.Tests;

public sealed class HomeBackupTests : IDisposable
{
    private readonly TemporaryStore _store = new();
    private readonly TemporaryHome _target = new();
    private readonly string _archive;

    public HomeBackupTests()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_store.Paths.Home)!);
        _archive = Path.Combine(Path.GetDirectoryName(_store.Paths.Home)!, "backup.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(_target.Paths.Home)!);
    }

    public void Dispose()
    {
        _store.Dispose();
        _target.Dispose();
    }

    // ##### What goes in #####

    [Fact]
    public void The_archive_holds_the_home_folder_and_a_consistent_database_and_not_what_only_a_running_service_needs()
    {
        Seed();
        Directory.CreateDirectory(_store.Paths.ConfigDirectory);
        File.WriteAllText(_store.Paths.SecretsFile, "SECRET_KEY=hunter2");

        var written = Backup();

        using var archive = ZipFile.OpenRead(_archive);
        var names = archive.Entries.Select(entry => entry.FullName).ToArray();
        Assert.Equal(HomeBackup.ManifestName, names[0]);
        Assert.Contains("state/enkidu.db", names);
        Assert.Contains("skills/oncall/SKILL.md", names);
        Assert.Contains("files/report.md", names);
        Assert.Contains("state/attachments/chat/a.png", names);
        Assert.Contains("agents/", names);
        Assert.All(
            names,
            name => Assert.DoesNotMatch(@"^state/(logs|extensions|service\.|enkidu\.db-|backup-tmp-)", name));
        Assert.Equal(archive.Entries.Count(entry => !entry.FullName.EndsWith('/')) - 1, written);
        Assert.DoesNotContain(archive.Entries.Where(entry => !entry.FullName.EndsWith('/')), entry => ReadText(entry).Contains("hunter2", StringComparison.Ordinal));
        using var manifest = JsonDocument.Parse(ReadText(archive.GetEntry(HomeBackup.ManifestName)!));
        Assert.Equal(1, manifest.RootElement.GetProperty("Format").GetInt32());
        Assert.Equal(Database.SchemaVersion, manifest.RootElement.GetProperty("Schema").GetInt32());
        // No scratch copy of its own is left behind in the state folder.
        Assert.Equal(["backup-tmp-other"], Directory.GetDirectories(_store.Paths.StateDirectory, "backup-tmp-*").Select(Path.GetFileName));
    }

    [Fact]
    public void The_database_in_the_archive_is_one_file_that_opens_with_what_was_in_it()
    {
        Seed();
        Backup();
        var opened = Path.Combine(Path.GetDirectoryName(_store.Paths.Home)!, "opened.db");
        using (var archive = ZipFile.OpenRead(_archive))
        {
            archive.GetEntry("state/enkidu.db")!.ExtractToFile(opened);
        }

        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = opened, Pooling = false }.ToString());
        connection.Open();

        Assert.Equal(Database.SchemaVersion, connection.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.Equal("delete", connection.ExecuteScalar<string>("PRAGMA journal_mode"));
        Assert.Equal("search", connection.ExecuteScalar<string>("SELECT name FROM trusted_tools"));
    }

    [Fact]
    public void A_backup_can_be_written_to_a_stream_that_cannot_seek()
    {
        Seed();
        using var memory = new MemoryStream();

        HomeBackup.Write(new WriteOnly(memory), _store.Paths, _store.Database, TimeProvider.System, CancellationToken.None);

        using var archive = new ZipArchive(new MemoryStream(memory.ToArray()));
        Assert.NotNull(archive.GetEntry("files/report.md"));
    }

    [Fact]
    public void A_link_is_not_followed_out_of_the_home_folder()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating a link needs a privilege on Windows.");
        Seed();
        var outside = Path.Combine(Path.GetDirectoryName(_store.Paths.Home)!, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "private.txt"), "not yours");
        Directory.CreateSymbolicLink(Path.Combine(_store.Paths.Home, "files", "away"), outside);
        File.CreateSymbolicLink(Path.Combine(_store.Paths.Home, "files", "also.txt"), Path.Combine(outside, "private.txt"));

        Backup();

        using var archive = ZipFile.OpenRead(_archive);
        Assert.DoesNotContain(archive.Entries, entry => entry.FullName.Contains("away", StringComparison.Ordinal) || entry.FullName.Contains("also", StringComparison.Ordinal));
    }

    // ##### Putting it back #####

    [Fact]
    public void A_backup_restores_into_an_empty_home_with_its_files_database_and_scripts()
    {
        Seed();
        var script = Path.Combine(_store.Paths.Home, "tools", "run.sh");
        Directory.CreateDirectory(Path.GetDirectoryName(script)!);
        File.WriteAllText(script, "#!/bin/sh\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead);
        }

        Backup();
        var restored = HomeBackup.Restore(_target.Paths, _archive, replace: false, TimeProvider.System);

        Assert.Equal(Database.SchemaVersion, restored.Manifest.Schema);
        Assert.Null(restored.SetAside);
        Assert.Equal("Be strict.", File.ReadAllText(Path.Combine(_target.Paths.Home, "skills", "oncall", "SKILL.md")));
        Assert.Equal("# Report", File.ReadAllText(Path.Combine(_target.Paths.Home, "files", "report.md")));
        Assert.Equal(restored.Files, Directory.EnumerateFiles(_target.Paths.Home, "*", SearchOption.AllDirectories).Count());
        using var database = new Database(_target.Paths.DatabaseFile);
        database.Migrate();
        using (var connection = database.Open())
        {
            Assert.Equal("search", connection.ExecuteScalar<string>("SELECT name FROM trusted_tools"));
        }

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead,
                File.GetUnixFileMode(Path.Combine(_target.Paths.Home, "tools", "run.sh")));
        }
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("a/../../evil.txt")]
    [InlineData("/etc/evil.txt")]
    [InlineData("a\\evil.txt")]
    [InlineData("c:evil.txt")]
    public void An_archive_with_a_name_that_would_leave_the_home_folder_is_refused_before_anything_is_written(string name)
    {
        Backup();
        Add(_archive, name, "evil");

        var refused = Assert.Throws<InvalidDataException>(() => HomeBackup.Restore(_target.Paths, _archive, replace: false, TimeProvider.System));

        Assert.Contains("not safe", refused.Message);
        AssertNothingWritten();
    }

    [Fact]
    public void A_file_that_is_not_a_backup_or_was_made_by_a_newer_enkidu_is_refused_with_nothing_written()
    {
        File.WriteAllText(_archive, "not a zip");
        Assert.Throws<InvalidDataException>(() => HomeBackup.Restore(_target.Paths, _archive, replace: false, TimeProvider.System));
        File.Delete(_archive);
        using (var plain = ZipFile.Open(_archive, ZipArchiveMode.Create))
        {
            plain.CreateEntry("a.txt");
        }

        var notMade = Assert.Throws<InvalidDataException>(() => HomeBackup.Restore(_target.Paths, _archive, replace: false, TimeProvider.System));
        File.Delete(_archive);
        Write(_archive, new BackupManifest(1, "9.9.9", Database.SchemaVersion + 1, DateTimeOffset.UnixEpoch));

        var newer = Assert.Throws<InvalidDataException>(() => HomeBackup.Restore(_target.Paths, _archive, replace: false, TimeProvider.System));
        File.Delete(_archive);
        Write(_archive, new BackupManifest(2, "9.9.9", 1, DateTimeOffset.UnixEpoch));

        var otherFormat = Assert.Throws<InvalidDataException>(() => HomeBackup.Restore(_target.Paths, _archive, replace: false, TimeProvider.System));

        Assert.Contains("not a backup made by", otherFormat.Message);
        Assert.Contains("not a backup made by", notMade.Message);
        Assert.Contains($"supports up to {Database.SchemaVersion}. Update enkidu.", newer.Message);
        AssertNothingWritten();
    }

    [Fact]
    public void A_running_service_stops_a_restore_and_nothing_changes()
    {
        Seed();
        Backup();
        using var service = ServiceLock.TryAcquire(_target.Paths);

        var refused = Assert.Throws<IOException>(() => HomeBackup.Restore(_target.Paths, _archive, replace: true, TimeProvider.System));

        Assert.Contains("Run `enkidu stop` first", refused.Message);
        Assert.Equal([_target.Paths.LockFile], Directory.EnumerateFiles(_target.Paths.Home, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void A_home_that_holds_data_is_kept_unless_asked_and_then_it_is_moved_aside_whole()
    {
        Seed();
        Backup();
        Directory.CreateDirectory(Path.Combine(_target.Paths.Home, "files"));
        File.WriteAllText(Path.Combine(_target.Paths.Home, "files", "mine.txt"), "mine");

        var refused = Assert.Throws<IOException>(() => HomeBackup.Restore(_target.Paths, _archive, replace: false, TimeProvider.System));
        var restored = HomeBackup.Restore(_target.Paths, _archive, replace: true, TimeProvider.System);

        Assert.Contains("--replace", refused.Message);
        Assert.NotNull(restored.SetAside);
        Assert.Matches(@"-before-restore-\d{8}-\d{6}$", restored.SetAside);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(restored.SetAside, "files", "mine.txt")));
        Assert.False(File.Exists(Path.Combine(_target.Paths.Home, "files", "mine.txt")));
        Assert.Equal("# Report", File.ReadAllText(Path.Combine(_target.Paths.Home, "files", "report.md")));
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void The_permissions_in_an_archive_are_cut_to_the_usual_nine_and_leave_the_owner_able_to_use_the_file()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no such permissions.");
        Backup();
        using (var archive = ZipFile.Open(_archive, ZipArchiveMode.Update))
        {
            foreach (var (name, mode) in new[] { ("setuid.sh", 0b100_111_101_101), ("group-only.txt", 0b000_000_100_000) })
            {
                var entry = archive.CreateEntry(name);
                using (var writer = new StreamWriter(entry.Open()))
                {
                    writer.Write("x");
                }

                entry.ExternalAttributes = mode << 16;
            }
        }

        HomeBackup.Restore(_target.Paths, _archive, replace: false, TimeProvider.System);

        Assert.Equal((UnixFileMode)0b111_101_101, File.GetUnixFileMode(Path.Combine(_target.Paths.Home, "setuid.sh")));
        Assert.Equal((UnixFileMode)0b110_100_000, File.GetUnixFileMode(Path.Combine(_target.Paths.Home, "group-only.txt")));
    }

    [Fact]
    public void A_restore_that_fails_part_way_leaves_the_home_as_it_was()
    {
        Backup();
        // Two entries of one name, which cannot both be extracted.
        Add(_archive, "twice.txt", "one");
        Add(_archive, "twice.txt", "two");
        Directory.CreateDirectory(_target.Paths.Home);
        File.WriteAllText(Path.Combine(_target.Paths.Home, "mine.txt"), "mine");

        Assert.Throws<IOException>(() => HomeBackup.Restore(_target.Paths, _archive, replace: true, TimeProvider.System));

        Assert.Equal("mine", File.ReadAllText(Path.Combine(_target.Paths.Home, "mine.txt")));
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(_target.Paths.Home)!, "*restoring*"));
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(_target.Paths.Home)!, "*before-restore*"));
    }

    // ##### Helpers #####

    private int Backup()
    {
        using var file = File.Create(_archive);
        return HomeBackup.Write(file, _store.Paths, _store.Database, TimeProvider.System, CancellationToken.None);
    }

    private void Seed()
    {
        Put("skills/oncall/SKILL.md", "Be strict.");
        Put("files/report.md", "# Report");
        Put("state/attachments/chat/a.png", "png");
        Put("state/logs/service.log", "line");
        Put("state/extensions/greeter/credentials.json", "{}");
        Put("state/extensions/greeter/credentials.json", "{}");
        Put("state/service.json", "{}");
        // What another backup that is being made at this moment has put there.
        Put("state/backup-tmp-other/enkidu.db", "half a copy");
        using var connection = _store.Database.Open();
        connection.Execute("INSERT INTO trusted_tools (space, name, hash, trusted_at) VALUES ('', 'search', 'abc', '2026-01-01')");
    }

    private void Put(string relative, string text)
    {
        var path = Path.Combine(_store.Paths.Home, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private void AssertNothingWritten()
    {
        Assert.False(Directory.Exists(_target.Paths.Home));
        Assert.Empty(Directory.GetFileSystemEntries(Path.GetDirectoryName(_target.Paths.Home)!));
    }

    private static string ReadText(ZipArchiveEntry entry)
    {
        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }

    private static void Add(string archivePath, string name, string text)
    {
        using var archive = ZipFile.Open(archivePath, ZipArchiveMode.Update);
        using var writer = new StreamWriter(archive.CreateEntry(name).Open());
        writer.Write(text);
    }

    private static void Write(string archivePath, BackupManifest manifest)
    {
        using var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create);
        using var writer = archive.CreateEntry(HomeBackup.ManifestName).Open();
        JsonSerializer.Serialize(writer, manifest);
    }

    private sealed class WriteOnly(Stream inner) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    }
}
