using Enkidu.Core.Diagnosis;

namespace Enkidu.Core.Tests;

public sealed class DoctorTests : IDisposable
{
    private const string Secret = "hunter2-correct-horse";

    private readonly TemporaryHome _home = new();

    public DoctorTests() => HomeBootstrap.Run(_home.Paths);

    public void Dispose() => _home.Dispose();

    [Fact]
    public void A_new_home_has_nothing_wrong_with_it() => Assert.Empty(Examine());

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

    [Fact]
    public void A_secrets_file_that_cannot_be_opened_is_broken()
    {
        Directory.CreateDirectory(_home.Paths.ConfigDirectory);
        File.WriteAllText(_home.Paths.SecretsFile, $"OPENROUTER_API_KEY={Secret}\n");
        using var held = new FileStream(_home.Paths.SecretsFile, FileMode.Open, FileAccess.Read, FileShare.None);

        var finding = Assert.Single(Doctor.Examine(_home.Paths));

        Assert.Equal(FindingLevel.Broken, finding.Level);
        Assert.Equal(_home.Paths.SecretsFile, finding.Place);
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
            .Order(StringComparer.Ordinal)
            .Select(path => File.Exists(path) ? $"{path}:{Convert.ToHexString(File.ReadAllBytes(path))}" : path),
    ];
}
