namespace Enkidu.Core.Tests;

public sealed class SecretsTests : IDisposable
{
    private readonly TemporaryHome _home = new();

    public void Dispose() => _home.Dispose();

    private Secrets FileOnly => new(_home.Paths, _ => null);

    [Fact]
    public void A_token_is_created_once_and_then_reused()
    {
        var created = FileOnly.GetOrCreateApiToken();

        Assert.Matches("^[0-9a-f]{64}$", created);
        Assert.Equal(created, FileOnly.GetOrCreateApiToken());
        Assert.Equal(created, FileOnly.Find(Secrets.ApiTokenName));
        Assert.Equal($"ENKIDU_API_TOKEN={created}\n", File.ReadAllText(_home.Paths.SecretsFile));
    }

    [Theory]
    [InlineData("OTHER_KEY=keep-me", "\n")]
    [InlineData("# ENKIDU_API_TOKEN=commented-out\nOTHER_KEY=keep-me\n", "")]
    [InlineData("OTHER_KEY=keep-me\nENKIDU_API_TOKEN=\n", "")]
    public void Creating_the_token_keeps_what_the_file_already_holds(string existing, string separator)
    {
        WriteSecretsFile(existing);

        var token = FileOnly.GetOrCreateApiToken();

        Assert.Equal(token, FileOnly.Find(Secrets.ApiTokenName));
        Assert.Equal("keep-me", FileOnly.Find("OTHER_KEY"));
        Assert.Equal($"{existing}{separator}ENKIDU_API_TOKEN={token}\n", File.ReadAllText(_home.Paths.SecretsFile));
    }

    [Fact]
    public void A_temporary_file_left_by_an_interrupted_write_does_not_block_the_next_one()
    {
        WriteSecretsFile("OTHER_KEY=keep-me\n");
        File.WriteAllText(_home.Paths.SecretsFile + ".tmp", "half-written");

        var token = FileOnly.GetOrCreateApiToken();

        Assert.Equal(token, FileOnly.Find(Secrets.ApiTokenName));
        Assert.False(File.Exists(_home.Paths.SecretsFile + ".tmp"));
    }

    [Fact]
    public void A_token_already_in_the_file_is_used_even_with_spaces_around_it()
    {
        WriteSecretsFile("  ENKIDU_API_TOKEN = from=file  \r\n");

        Assert.Equal("from=file", FileOnly.GetOrCreateApiToken());
    }

    [Fact]
    public void An_environment_variable_wins_and_nothing_is_written()
    {
        var secrets = new Secrets(_home.Paths, name => name == Secrets.ApiTokenName ? "from-environment" : null);

        Assert.Equal("from-environment", secrets.GetOrCreateApiToken());
        Assert.False(File.Exists(_home.Paths.SecretsFile));
    }

    [Fact]
    public void A_file_that_cannot_be_read_for_the_moment_leaves_the_token_as_it_was()
    {
        WriteSecretsFile("ENKIDU_API_TOKEN=newer\n");

        using (new FileStream(_home.Paths.SecretsFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal("last", FileOnly.CurrentApiToken("last"));
        }

        Assert.Equal("newer", FileOnly.CurrentApiToken("last"));
    }

    [Fact]
    public void On_Linux_only_the_owner_can_read_the_secrets()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not exist on Windows.");
            return;
        }

        WriteSecretsFile("OTHER_KEY=keep-me\n");
        File.SetUnixFileMode(_home.Paths.SecretsFile, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherRead);

        FileOnly.GetOrCreateApiToken();

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(_home.Paths.SecretsFile));
    }

    private void WriteSecretsFile(string content)
    {
        Directory.CreateDirectory(_home.Paths.ConfigDirectory);
        File.WriteAllText(_home.Paths.SecretsFile, content);
    }
}
