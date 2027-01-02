using Enkidu.Core.Diagnosis;
using Enkidu.Core.Storage;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class DoctorTests : IDisposable
{
    private const string Secret = "hunter2-correct-horse";

    private readonly TemporaryHome _home = new();

    public DoctorTests() => HomeBootstrap.Run(_home.Paths);

    public void Dispose() => _home.Dispose();

    [Fact]
    public void A_new_home_has_nothing_wrong_with_it() => Assert.Empty(Examine());

    [Fact]
    public void An_extension_that_cannot_be_loaded_is_broken()
    {
        var folder = Path.Combine(_home.Paths.ExtensionsDirectory, "greeter");
        Directory.CreateDirectory(folder);

        var finding = Assert.Single(Examine());

        Assert.Equal(FindingLevel.Broken, finding.Level);
        Assert.Equal(folder, finding.Place);
        Assert.Equal("There is no greeter.dll in the folder.", finding.Problem);
        Assert.Equal("Put one built for this Enkidu in the folder, or remove the folder.", finding.Remedy);
        Assert.Null(finding.Repair);
    }

    [Fact]
    public void A_good_extension_is_not_reported_and_is_not_started()
    {
        // It would throw if it were asked to register.
        File.WriteAllText(Path.Combine(InstalledExtension.Put(_home.Paths, "greeter"), "fail"), "");

        Assert.Empty(Examine());
    }

    [Theory]
    [InlineData("service:\n  prot: 1\n", "there is no setting `prot`")]
    [InlineData("service:\n  port: 70000\n", "must be between 1 and 65535")]
    [InlineData("model: [\n", "line ")]
    public void A_config_file_that_cannot_be_used_is_broken(string content, string said)
    {
        File.WriteAllText(_home.Paths.ConfigFile, content);

        var finding = Assert.Single(Examine());

        Assert.Equal(FindingLevel.Broken, finding.Level);
        Assert.Equal("config.yaml", finding.Place);
        Assert.Contains(said, finding.Problem);
    }

    [Theory]
    [InlineData("policies/default.yaml")]
    [InlineData("spaces/work/policy.yaml")]
    [InlineData("agents/writer/policy.yaml")]
    [InlineData("spaces/work/agents/writer/policy.yaml")]
    public void A_policy_file_that_cannot_be_used_is_broken(string file)
    {
        Write(file, "tools:\n  shell: maybe\n");

        var finding = Assert.Single(Examine());

        Assert.Equal(FindingLevel.Broken, finding.Level);
        Assert.Equal(file, finding.Place);
        Assert.Contains("must be allow, ask or deny", finding.Problem);
    }

    [Theory]
    [InlineData($"entries:\n  bank:\n    site: https://bank.example\n    username: me\n    {Secret}: x\n", "line 5")]
    [InlineData($"entries: [{Secret}\n", "line ")]
    [InlineData($"entries:\n  bank:\n    password: {Secret}\n", "entry")]
    public void A_vault_that_cannot_be_read_is_broken_and_none_of_it_is_repeated(string content, string said)
    {
        Directory.CreateDirectory(_home.Paths.ConfigDirectory);
        File.WriteAllText(_home.Paths.VaultFile, content);

        var finding = Assert.Single(Examine());

        Assert.Equal(FindingLevel.Broken, finding.Level);
        Assert.Equal(_home.Paths.VaultFile, finding.Place);
        Assert.Contains(said, finding.Problem);
        Assert.DoesNotContain(Secret, finding.ToString());
    }

    [Fact]
    public void Sign_ins_that_cannot_be_read_are_broken_and_none_of_them_is_repeated()
    {
        Directory.CreateDirectory(_home.Paths.ConfigDirectory);
        File.WriteAllText(_home.Paths.AccountsFile, $"{{\n  \"google\": {Secret}\n}}\n");

        var finding = Assert.Single(Examine());

        Assert.Equal(FindingLevel.Broken, finding.Level);
        Assert.Equal(_home.Paths.AccountsFile, finding.Place);
        Assert.Contains("line 2", finding.Problem);
        Assert.DoesNotContain(Secret, finding.ToString());
    }

    [Theory]
    [InlineData("secrets.env")]
    [InlineData("vault.yaml")]
    [InlineData("accounts.json")]
    public void A_file_of_secrets_that_cannot_be_opened_is_broken(string name)
    {
        Directory.CreateDirectory(_home.Paths.ConfigDirectory);
        var file = Path.Combine(_home.Paths.ConfigDirectory, name);
        File.WriteAllText(file, "");
        using var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);

        var finding = Assert.Single(Doctor.Examine(_home.Paths));

        Assert.Equal(FindingLevel.Broken, finding.Level);
        Assert.Equal(file, finding.Place);
    }

    [Theory]
    [InlineData("skills/tidy/SKILL.md", "skills/tidy")]
    [InlineData("agents/writer/AGENT.md", "agents/writer")]
    [InlineData("spaces/home/SPACE.md", "spaces/home")]
    [InlineData("tasks/daily.md", "tasks/daily.md")]
    [InlineData("tools/mine/TOOL.md", "tools/mine")]
    [InlineData("knowledge/notes.md", "knowledge/notes")]
    [InlineData("spaces/work/skills/tidy/SKILL.md", "spaces/work/skills/tidy")]
    [InlineData("spaces/work/agents/writer/AGENT.md", "spaces/work/agents/writer")]
    [InlineData("spaces/work/tasks/daily.md", "spaces/work/tasks/daily.md")]
    [InlineData("spaces/work/knowledge/notes.md", "spaces/work/knowledge/notes")]
    [InlineData("spaces/work/tools/mine/TOOL.md", "spaces/work/tools/mine")]
    public void A_file_of_the_users_that_is_left_out_is_broken(string file, string place)
    {
        Write("spaces/work/SPACE.md", "---\nname: work\ndescription: Work.\n---\n");
        Write(file, "no front matter\n");

        var finding = Assert.Single(Examine());

        Assert.Equal(FindingLevel.Broken, finding.Level);
        Assert.Equal(place, finding.Place);
        Assert.Contains("---", finding.Problem);
    }

    [Theory]
    [InlineData("mcp.yaml")]
    [InlineData("spaces/work/mcp.yaml")]
    public void A_server_that_cannot_be_used_is_broken(string file)
    {
        Write(file, "servers:\n  search: {}\n");

        var finding = Assert.Single(Examine());

        Assert.Equal(FindingLevel.Broken, finding.Level);
        Assert.Equal($"{file}: search", finding.Place);
    }

    [Fact]
    public void A_database_in_order_is_not_reported()
    {
        Migrated().Dispose();

        Assert.Empty(Examine());
    }

    [Fact]
    public void A_database_that_is_damaged_is_broken_and_left_as_it_is()
    {
        Migrated().Dispose();
        using (var file = new FileStream(_home.Paths.DatabaseFile, FileMode.Open))
        {
            file.Position = 4096;
            file.Write(Enumerable.Repeat((byte)0xFF, 8192).ToArray());
        }

        var before = File.ReadAllBytes(_home.Paths.DatabaseFile);

        var finding = Assert.Single(Doctor.Examine(_home.Paths));

        Assert.Equal(FindingLevel.Broken, finding.Level);
        Assert.Equal("state/enkidu.db", finding.Place);
        Assert.Contains("enkidu restore", finding.Remedy);
        Assert.Equal(before, File.ReadAllBytes(_home.Paths.DatabaseFile));
    }

    [Fact]
    public void A_database_from_a_newer_version_is_broken()
    {
        using (var database = Migrated())
        using (var connection = database.Open())
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"PRAGMA user_version = {Database.SchemaVersion + 1}";
            command.ExecuteNonQuery();
        }

        var finding = Assert.Single(Doctor.Examine(_home.Paths));

        Assert.Equal("state/enkidu.db", finding.Place);
        Assert.Contains("newer", finding.Problem);
    }

    [Fact]
    public void Files_without_an_id_are_not_given_one_by_looking()
    {
        Write("spaces/work/SPACE.md", "---\nname: work\ndescription: Work.\n---\n");
        Write("spaces/work/agents/writer/AGENT.md", "---\nname: writer\ndescription: Writes.\n---\n");
        Write("spaces/work/tasks/daily.md", "---\nname: daily\ntitle: Daily\n---\nDo it.\n");

        Assert.Empty(Examine());
    }

    [Theory]
    [InlineData("config.yaml")]
    [InlineData("policies/default.yaml")]
    [InlineData("USER.md")]
    public void A_default_file_that_is_gone_is_warned_about_and_can_be_made_again(string file)
    {
        File.Delete(Path.Combine(_home.Paths.Home, file));
        File.Delete(_home.Paths.LearningFile);

        var finding = Assert.Single(Examine(), found => found.Place == file);
        finding.Repair!.Apply();

        Assert.Equal(FindingLevel.Warning, finding.Level);
        // Only what was asked about is made.
        Assert.Equal("LEARNING.md", Assert.Single(Examine()).Place);
    }

    [Fact]
    public void A_folder_to_work_in_that_is_not_there_is_warned_about()
    {
        var gone = Path.Combine(_home.Paths.Home, "gone");
        Write("config.yaml", $"chats:\n  working_folder: '{gone}'\n");
        Write("spaces/work/SPACE.md", $"---\nname: work\ndescription: Work.\nworking_folder: '{gone}'\n---\n");
        Write("spaces/home/SPACE.md", $"---\nname: home\ndescription: Home.\nworking_folder: '{_home.Paths.Home}'\n---\n");

        var findings = Examine();

        Assert.Equal(["config.yaml", "spaces/work/SPACE.md"], findings.Select(finding => finding.Place));
        Assert.All(findings, finding => Assert.Equal((FindingLevel.Warning, null), (finding.Level, finding.Repair)));
        Assert.All(findings, finding => Assert.Contains(gone, finding.Problem));
    }

    [Theory]
    [InlineData("required", "no bwrap", 2)]
    [InlineData("required", null, 0)]
    [InlineData("auto", "no bwrap", 0)]
    public void A_sandbox_that_is_required_and_cannot_be_had_is_broken(string mode, string? unavailable, int expected)
    {
        Write("config.yaml", $"sandbox:\n  mode: {mode}\n");
        Write("spaces/work/SPACE.md", $"---\nname: work\ndescription: Work.\nsandbox: {mode}\n---\n");

        var findings = Doctor.Examine(_home.Paths, settings => Sandbox.ForTests(settings, [], [], unavailable: unavailable));

        Assert.Equal(new[] { "config.yaml", "spaces/work/SPACE.md" }.Take(expected), findings.Select(finding => finding.Place));
        Assert.All(findings, finding => Assert.Equal(FindingLevel.Broken, finding.Level));
        Assert.All(findings, finding => Assert.Contains("no bwrap", finding.Problem));
    }

    [Theory]
    [InlineData("policies/default.yaml")]
    [InlineData("spaces/work/policy.yaml")]
    [InlineData("agents/writer/policy.yaml")]
    public void Changing_things_without_asking_is_warned_about(string file)
    {
        Write(file, "tools:\n  shell: allow\n  edit_file: allow\n  write_file: ask\n  web_search: allow\n");

        var findings = Examine();

        Assert.Equal(["shell", "edit_file"], findings.Select(finding => finding.Problem.Split(' ')[0]));
        Assert.All(findings, finding => Assert.Equal((FindingLevel.Warning, file, null), (finding.Level, finding.Place, finding.Repair)));
    }

    private Database Migrated()
    {
        var database = new Database(_home.Paths.DatabaseFile);
        database.Migrate();
        return database;
    }

    private void Write(string file, string content)
    {
        var path = Path.Combine(_home.Paths.Home, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    // Looking must change nothing, so every look is checked for that.
    private IReadOnlyList<Finding> Examine()
    {
        var before = Everything();
        var findings = Doctor.Examine(_home.Paths);
        Assert.Equal(before, Everything());
        return findings;
    }

    private string[] Everything() =>
    [
        .. new[] { _home.Paths.Home, _home.Paths.ConfigDirectory }
            .Where(Directory.Exists)
            .SelectMany(root => Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories))
            .Where(path => !path.EndsWith("-wal", StringComparison.Ordinal) && !path.EndsWith("-shm", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(path => File.Exists(path) ? $"{path}:{Convert.ToHexString(File.ReadAllBytes(path))}" : path),
    ];
}
