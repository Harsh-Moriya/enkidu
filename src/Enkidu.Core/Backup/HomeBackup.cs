using System.IO.Compression;
using System.Text.Json;
using Dapper;
using Enkidu.Core.Spaces;
using Enkidu.Core.Storage;
using Microsoft.Data.Sqlite;

namespace Enkidu.Core.Backup;

/// <summary>What a backup says about itself, in <c>backup.json</c>, its first entry.</summary>
/// <param name="Format">The layout of the archive.</param>
/// <param name="Version">The enkidu that made it.</param>
/// <param name="Schema">The version of the database it holds.</param>
/// <param name="Home">The home folder it was made from; null in a backup of an older enkidu.</param>
/// <param name="UserHome">The folder of the user enkidu ran as; null likewise.</param>
public sealed record BackupManifest(
    int Format, string Version, int Schema, DateTimeOffset CreatedAt, string? Home = null, string? UserHome = null);

/// <param name="Files">How many files were restored.</param>
/// <param name="SetAside">Where the home folder that was there before now is; null when there was none.</param>
/// <param name="Missing">Folders that chats or spaces are set to work in and that this computer does not have.</param>
/// <param name="FromAnotherSystem">The archive was made on Windows and restored elsewhere, or the other way round, so no folder was renamed.</param>
/// <param name="Keys">The files of keys that came with it, now in the config folder; empty for a plain backup.</param>
public sealed record RestoreResult(
    BackupManifest Manifest, int Files, string? SetAside, IReadOnlyList<string> Missing, bool FromAnotherSystem, IReadOnlyList<string> Keys);

/// <summary>
/// A zip of the home folder: the settings, agents, knowledge and files, and the database as one consistent copy. Left out are the
/// secrets, which are kept apart from the home folder, and what only the running service needs: its logs, its lock and record,
/// and the state of the claude program and of the extensions. A move file is such a zip with one more entry, the secrets sealed with a code.
/// </summary>
public static class HomeBackup
{
    public const string ManifestName = "backup.json";

    private const string KeysEntry = "keys.enc";

    private const int CurrentFormat = 1;

    // Inside the state folder, what is left out; the database goes in as a copy of its own.
    private static readonly string[] KeptOut =
        ["enkidu.db", "enkidu.db-wal", "enkidu.db-shm", "service.lock", "service.json", "logs", "claude", "extensions"];

    private const string DatabaseEntry = "state/enkidu.db";

    private const string ScratchPrefix = "backup-tmp-";

    /// <summary>Writes the archive of a home folder that a service may be using, to a stream that need not seek.</summary>
    /// <param name="userHome">The folder of the user enkidu runs as, when it is not the one of this process.</param>
    /// <param name="code">A code from <see cref="MoveCode.New"/>, to take the keys along, sealed with it; null leaves them out.</param>
    /// <returns>The number of files in it, the keys apart.</returns>
    public static int Write(
        Stream output, EnkiduPaths paths, Database database, TimeProvider time, CancellationToken cancellationToken,
        string? userHome = null, string? code = null)
    {
        var manifest = new BackupManifest(
            CurrentFormat, Contracts.ProductVersion.Current, Database.SchemaVersion, time.GetUtcNow(), paths.Home, userHome ?? UserHome);
        using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        var entry = archive.CreateEntry(ManifestName);
        using (var writer = entry.Open())
        {
            JsonSerializer.Serialize(writer, manifest);
        }

        var files = AddDatabase(archive, paths, database);
        files += AddFolder(archive, paths.Home, "", cancellationToken);
        if (code is not null)
        {
            var keys = KeyFiles(paths).Where(File.Exists).ToDictionary(path => Path.GetFileName(path), SharedFile.ReadAllText);
            using var target = archive.CreateEntry(KeysEntry, CompressionLevel.NoCompression).Open();
            target.Write(MoveCode.Seal(code, keys));
        }

        return files;
    }

    private static string[] KeyFiles(EnkiduPaths paths) => [paths.SecretsFile, paths.VaultFile, paths.AccountsFile];

    private static int AddDatabase(ZipArchive archive, EnkiduPaths paths, Database database)
    {
        // A copy made inside the state folder, which only the owner can enter, since it holds every chat.
        var scratch = Path.Combine(paths.StateDirectory, ScratchPrefix + Guid.NewGuid().ToString("N"));
        OwnerOnlyDirectory.Create(scratch);
        try
        {
            var copy = Path.Combine(scratch, "enkidu.db");
            using (var source = database.Open())
            using (var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = copy, Pooling = false }.ToString()))
            {
                target.Open();
                source.BackupDatabase(target);
                // A file of its own, which needs no -wal beside it once restored.
                target.Execute("PRAGMA journal_mode = DELETE");
            }

            AddFile(archive, copy, DatabaseEntry);
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }

        return 1;
    }

    private static int AddFolder(ZipArchive archive, string folder, string relative, CancellationToken cancellationToken)
    {
        var files = 0;
        foreach (var info in new DirectoryInfo(folder).EnumerateFileSystemInfos())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = relative.Length == 0 ? info.Name : $"{relative}/{info.Name}";
            // A link may lead anywhere, such as out of the home folder, and is not followed.
            if (IsKeptOut(name) || info.LinkTarget is not null)
            {
                continue;
            }

            if (info is DirectoryInfo directory)
            {
                archive.CreateEntry(name + "/");
                files += AddFolder(archive, directory.FullName, name, cancellationToken);
            }
            else if (AddFile(archive, info.FullName, name))
            {
                files++;
            }
        }

        return files;
    }

    private static bool IsKeptOut(string name) =>
        name.Split('/') is ["state", var inside, ..] && (KeptOut.Contains(inside, StringComparer.OrdinalIgnoreCase)
            || inside.StartsWith(ScratchPrefix, StringComparison.Ordinal));

    // False for a file that went away since it was listed.
    private static bool AddFile(ZipArchive archive, string path, string name)
    {
        FileStream source;
        try
        {
            source = SharedFile.OpenRead(path);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }

        using (source)
        {
            var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
            // The zip format starts in 1980.
            entry.LastWriteTime = File.GetLastWriteTimeUtc(path) is var written && written.Year >= 1980 ? written : new DateTime(1980, 1, 1);
            if (!OperatingSystem.IsWindows())
            {
                // So that a script is still one after it comes back.
                entry.ExternalAttributes = (int)File.GetUnixFileMode(path) << 16;
            }

            using var target = entry.Open();
            source.CopyTo(target);
        }

        return true;
    }

    /// <summary>
    /// Puts the contents of an archive in place of the home folder. Nothing is touched unless the archive is whole and not newer
    /// than this enkidu, no service is using the folder, and the folder is empty or <paramref name="replace"/> is given, in which
    /// case what is there is moved aside, never deleted. Settings that name a folder of the computer the archive was made on
    /// name the one of this computer. Keys that come with the archive replace those here, which are renamed and kept.
    /// </summary>
    /// <param name="code">Asked for the code of an archive that holds keys, before anything is touched.</param>
    /// <param name="replaceUnused">Also set aside and replace a home folder that holds data but no chats.</param>
    /// <exception cref="InvalidDataException">The file is not an archive made by enkidu, or is unsafe or newer.</exception>
    /// <exception cref="IOException">A service is using the home folder, or it holds data and was not to be replaced.</exception>
    public static RestoreResult Restore(
        EnkiduPaths paths, string archivePath, bool replace, TimeProvider time, string? userHome = null, Func<string>? code = null,
        bool replaceUnused = false)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        var manifest = ReadManifest(archive);
        var entries = archive.Entries.Where(entry => entry.FullName is not (ManifestName or KeysEntry)).ToArray();
        foreach (var entry in entries)
        {
            CheckName(entry.FullName);
        }

        var staging = $"{paths.Home.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)}.restoring-{time.GetUtcNow():yyyyMMdd-HHmmss}";
        var held = ServiceLock.TryAcquire(paths)
            ?? throw new IOException($"A service is using {paths.Home}. Run `enkidu stop` first, then restore.");
        bool holdsData;
        Dictionary<string, string> keys;
        using (held)
        {
            holdsData = Directory.EnumerateFiles(paths.Home, "*", SearchOption.AllDirectories)
                .Any(file => !string.Equals(file, paths.LockFile, StringComparison.OrdinalIgnoreCase));
            if (holdsData && !replace && !(replaceUnused && !HasChats(paths)))
            {
                throw new IOException($"{paths.Home} already holds data. Add --replace to set it aside and restore into a fresh one.");
            }

            // Once it is known that the archive may be restored, and before anything of it is written.
            keys = archive.GetEntry(KeysEntry) is { } sealedKeys ? OpenKeys(sealedKeys, code) : [];
            Extract(entries, staging);
            try
            {
                MovedPaths.Between(manifest, paths.Home, userHome ?? UserHome)?.Apply(staging);
            }
            catch
            {
                Directory.Delete(staging, recursive: true);
                throw;
            }
        }

        string? setAside = null;
        try
        {
            if (holdsData)
            {
                setAside = $"{paths.Home.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)}-before-restore-{time.GetUtcNow():yyyyMMdd-HHmmss}";
                Directory.Move(paths.Home, setAside);
            }
            else
            {
                Directory.Delete(paths.Home, recursive: true);
            }

            try
            {
                Directory.Move(staging, paths.Home);
            }
            catch
            {
                if (setAside is not null)
                {
                    Directory.Move(setAside, paths.Home);
                }

                throw;
            }
        }
        catch
        {
            Directory.Delete(staging, recursive: true);
            throw;
        }

        var restoredKeys = PutKeys(paths, keys, time);
        // What is here now is what is in use.
        MovedNote.Remove(paths);
        var fromAnotherSystem = manifest.Home is { } made && made.StartsWith('/') != paths.Home.StartsWith('/');
        return new RestoreResult(
            manifest, entries.Count(entry => !entry.FullName.EndsWith('/')), setAside, Missing(paths), fromAnotherSystem, restoredKeys);
    }

    private static Dictionary<string, string> OpenKeys(ZipArchiveEntry entry, Func<string>? code)
    {
        if (code is null)
        {
            throw new InvalidDataException("This file holds keys, so it takes its code to restore. Use `enkidu restore`.");
        }

        using var content = new MemoryStream();
        using (var stream = entry.Open())
        {
            stream.CopyTo(content);
        }

        return MoveCode.Open(code(), content.ToArray());
    }

    // Only the files that are known to hold keys, whatever else the sealed entry may name.
    private static List<string> PutKeys(EnkiduPaths paths, Dictionary<string, string> keys, TimeProvider time)
    {
        var put = new List<string>();
        foreach (var file in KeyFiles(paths))
        {
            var name = Path.GetFileName(file);
            if (!keys.TryGetValue(name, out var content))
            {
                continue;
            }

            if (File.Exists(file))
            {
                File.Move(file, $"{file}.before-restore-{time.GetUtcNow():yyyyMMdd-HHmmss}");
            }

            OwnerOnlyFile.Write(file, content);
            put.Add(name);
        }

        return put;
    }

    // Whether anything was ever said here. A chat that was only opened does not count.
    private static bool HasChats(EnkiduPaths paths)
    {
        if (!File.Exists(paths.DatabaseFile))
        {
            return false;
        }

        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = paths.DatabaseFile, Pooling = false }.ToString());
        connection.Open();
        return connection.ExecuteScalar<bool>("SELECT EXISTS (SELECT 1 FROM messages)");
    }

    private static string UserHome => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    // What the restored settings name and is not here, such as a project folder, which no backup holds.
    private static string[] Missing(EnkiduPaths paths)
    {
        var folders = new List<string>();
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = paths.DatabaseFile, Pooling = false }.ToString()))
        {
            if (File.Exists(paths.DatabaseFile))
            {
                connection.Open();
                folders.AddRange(connection.Query<string>("SELECT DISTINCT working_dir FROM conversations WHERE working_dir IS NOT NULL"));
            }
        }

        // A setting that cannot be read is said where it is used.
        try
        {
            folders.AddRange(SpaceLibrary.Scan(paths).Spaces.Select(space => space.WorkingFolder).OfType<string>());
            folders.AddRange(EnkiduConfig.Load(paths).ChatFolder is { } chats ? [chats] : Array.Empty<string>());
        }
        catch (InvalidDataException)
        {
        }

        return [.. folders.Distinct(StringComparer.Ordinal).Where(folder => !Directory.Exists(folder)).Order(StringComparer.Ordinal)];
    }

    private static BackupManifest ReadManifest(ZipArchive archive)
    {
        BackupManifest? manifest = null;
        try
        {
            if (archive.GetEntry(ManifestName) is { } entry)
            {
                using var reader = entry.Open();
                manifest = JsonSerializer.Deserialize<BackupManifest>(reader);
            }
        }
        catch (JsonException)
        {
        }

        if (manifest is null || manifest.Format != CurrentFormat)
        {
            throw new InvalidDataException("This is not a backup made by `enkidu backup`, or it was made by a different version of the format.");
        }

        if (manifest.Schema > Database.SchemaVersion)
        {
            throw new InvalidDataException(
                $"This backup was made by enkidu {manifest.Version} with database version {manifest.Schema}, but this enkidu supports up to {Database.SchemaVersion}. Update enkidu.");
        }

        return manifest;
    }

    // Only what stays inside the folder it is extracted to: a name that climbs out or names a drive would write anywhere.
    private static void CheckName(string name)
    {
        var segments = name.TrimEnd('/').Split('/');
        if (name.Length == 0 || name.Contains('\\') || name.Contains(':')
            || segments.Any(segment => segment is "" or "." or ".."))
        {
            throw new InvalidDataException($"The backup holds a name that is not safe to extract: {name}");
        }
    }

    private static void Extract(ZipArchiveEntry[] entries, string staging)
    {
        OwnerOnlyDirectory.Create(staging);
        try
        {
            foreach (var entry in entries)
            {
                var destination = Path.GetFullPath(Path.Combine(staging, entry.FullName));
                if (entry.FullName.EndsWith('/'))
                {
                    Directory.CreateDirectory(destination);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                entry.ExtractToFile(destination, overwrite: false);
                if (!OperatingSystem.IsWindows() && (entry.ExternalAttributes >> 16) is var mode and not 0)
                {
                    // Permission bits only, and always the owner's to read and write.
                    File.SetUnixFileMode(destination, (UnixFileMode)(mode & 0x1FF) | UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
            }
        }
        catch
        {
            Directory.Delete(staging, recursive: true);
            throw;
        }
    }
}
