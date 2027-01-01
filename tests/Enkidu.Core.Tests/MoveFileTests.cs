using System.IO.Compression;
using System.Text;
using Enkidu.Core.Backup;
using Enkidu.Core.Conversations;
using Enkidu.Core.Storage;

namespace Enkidu.Core.Tests;

/// <summary>A move file: a backup that holds the keys too, which only its code opens.</summary>
public sealed class MoveFileTests : IDisposable
{
    private const string Secret = "OPENROUTER_API_KEY=sk-or-very-secret-value-1234567890\nENKIDU_API_TOKEN=abc123def456\n";
    private const string Passwords = "entries:\n  shop:\n    site: https://shop.example\n    username: harsh\n    password: hunter2-is-not-a-password\n";

    private const string SignIns = """{"https://mail.example/mcp":{"Tokens":{"AccessToken":"an-access-token-123"}}}""";

    private readonly TemporaryStore _old = new();
    private readonly TemporaryHome _new = new();
    private readonly string _archive;

    public MoveFileTests()
    {
        _archive = Path.Combine(Path.GetDirectoryName(_old.Paths.Home)!, "move.zip");
        Put(_old.Paths.SecretsFile, Secret);
        Put(_old.Paths.VaultFile, Passwords);
        Put(_old.Paths.AccountsFile, SignIns);
        Put(Path.Combine(_old.Paths.Home, "files", "report.md"), "# Report");
    }

    public void Dispose()
    {
        _old.Dispose();
        _new.Dispose();
    }

    [Fact]
    public void The_keys_arrive_with_the_home_folder_and_those_that_were_there_are_set_aside()
    {
        var code = Write();
        Put(_new.Paths.SecretsFile, "ENKIDU_API_TOKEN=the-new-servers-own\n");

        // As a person types it: in small letters, and without the dashes.
        var restored = Restore(code.Replace("-", "").ToLowerInvariant());

        Assert.Equal(["secrets.env", "vault.yaml", "accounts.json"], restored.Keys);
        Assert.Equal(SignIns, File.ReadAllText(_new.Paths.AccountsFile));
        Assert.Equal(Secret, File.ReadAllText(_new.Paths.SecretsFile));
        Assert.Equal(Passwords, File.ReadAllText(_new.Paths.VaultFile));
        var kept = Assert.Single(Directory.GetFiles(_new.Paths.ConfigDirectory, "secrets.env.before-restore-*"));
        Assert.Equal("ENKIDU_API_TOKEN=the-new-servers-own\n", File.ReadAllText(kept));
        Assert.Equal("# Report", File.ReadAllText(Path.Combine(_new.Paths.Home, "files", "report.md")));
        Assert.False(File.Exists(Path.Combine(_new.Paths.Home, "keys.enc")));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(_new.Paths.SecretsFile));
        }
    }

    [Fact]
    public void No_key_can_be_read_out_of_the_file_without_the_code()
    {
        var code = Write();

        using var archive = ZipFile.OpenRead(_archive);
        foreach (var entry in archive.Entries)
        {
            using var content = new MemoryStream();
            using (var stream = entry.Open())
            {
                stream.CopyTo(content);
            }

            var text = Encoding.Latin1.GetString(content.ToArray());
            Assert.DoesNotContain("very-secret-value", text);
            Assert.DoesNotContain("hunter2", text);
            Assert.DoesNotContain("an-access-token", text);
            Assert.DoesNotContain(code, text);
        }

        // Sixteen letters and figures in fours, and another for the next file.
        Assert.Matches("^[0-9A-HJKMNP-TV-Z]{4}(-[0-9A-HJKMNP-TV-Z]{4}){3}$", code);
        Assert.NotEqual(code, MoveCode.New());
    }

    [Theory]
    [InlineData("0000-0000-0000-0000")]
    [InlineData("")]
    public void A_wrong_code_changes_nothing(string typed)
    {
        Write();
        Put(_new.Paths.SecretsFile, "ENKIDU_API_TOKEN=the-new-servers-own\n");
        Put(Path.Combine(_new.Paths.Home, "files", "mine.txt"), "mine");

        var refused = Assert.Throws<InvalidDataException>(() => Restore(typed, replace: true));

        Assert.Contains("Nothing was changed", refused.Message);
        Assert.Equal("ENKIDU_API_TOKEN=the-new-servers-own\n", File.ReadAllText(_new.Paths.SecretsFile));
        Assert.Equal([_new.Paths.SecretsFile], Directory.GetFiles(_new.Paths.ConfigDirectory));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(_new.Paths.Home, "files", "mine.txt")));
        Assert.DoesNotContain(
            Directory.GetDirectories(Path.GetDirectoryName(_new.Paths.Home)!), folder => folder.Contains(".restoring-") || folder.Contains("-before-restore-"));
    }

    [Fact]
    public void A_home_that_was_moved_away_is_in_use_again_once_something_is_restored_into_it()
    {
        var code = Write();
        MovedNote.Leave(_new.Paths, TimeProvider.System);
        Assert.Contains("enkidu move --cancel", MovedNote.Refusal(_new.Paths));

        Restore(code);

        Assert.Null(MovedNote.Refusal(_new.Paths));
    }

    // Whoever made the file knows its code, so what it names is not to be trusted.
    [Fact]
    public void A_move_file_cannot_write_anything_but_the_two_files_of_keys()
    {
        var code = Write();
        using (var archive = ZipFile.Open(_archive, ZipArchiveMode.Update))
        {
            archive.GetEntry("keys.enc")!.Delete();
            using var entry = archive.CreateEntry("keys.enc").Open();
            entry.Write(MoveCode.Seal(code, new Dictionary<string, string> { ["moved"] = "x", ["../outside.txt"] = "x", ["vault.yaml"] = Passwords }));
        }

        var restored = Restore(code);

        Assert.Equal(["vault.yaml"], restored.Keys);
        Assert.Equal([_new.Paths.VaultFile], Directory.GetFiles(_new.Paths.ConfigDirectory));
        Assert.False(File.Exists(Path.Combine(_new.Paths.ConfigDirectory, "..", "outside.txt")));
    }

    // What setup.sh asks on a server that may or may not have been used.
    [Fact]
    public void Over_a_home_nobody_has_spoken_in_it_restores_and_over_one_with_messages_it_does_not_even_ask()
    {
        var code = Write();
        HomeBootstrap.Run(_new.Paths);
        // A chat that was only opened is nothing to keep a move out for.
        InNewHome(store => store.Create(spaceId: null));

        var restored = HomeBackup.Restore(_new.Paths, _archive, replace: false, TimeProvider.System, code: () => code, replaceUnused: true);
        InNewHome(store => Assert.NotNull(store.PostMessage(store.Create(spaceId: null).Id, "hello")));
        var refused = Assert.Throws<IOException>(() => HomeBackup.Restore(
            _new.Paths, _archive, replace: false, TimeProvider.System, code: () => throw new InvalidOperationException(), replaceUnused: true));

        Assert.NotNull(restored.SetAside);
        Assert.Contains("already holds data", refused.Message);
    }

    private void InNewHome(Action<ConversationStore> act)
    {
        using var database = new Database(_new.Paths.DatabaseFile);
        database.Migrate();
        act(new ConversationStore(
            database, new EventLog(database, TimeProvider.System), TimeProvider.System, new ImageFiles(_new.Paths.AttachmentsDirectory)));
    }

    private string Write()
    {
        var code = MoveCode.New();
        using var file = File.Create(_archive);
        HomeBackup.Write(file, _old.Paths, _old.Database, TimeProvider.System, CancellationToken.None, code: code);
        return code;
    }

    private RestoreResult Restore(string code, bool replace = false) =>
        HomeBackup.Restore(_new.Paths, _archive, replace, TimeProvider.System, code: () => code);

    private static void Put(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
