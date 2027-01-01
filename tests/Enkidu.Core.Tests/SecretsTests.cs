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

    // The service saves a secret while the command that started it is reading the file, over and over.
    [Fact]
    public void A_secret_is_saved_while_the_file_is_being_read()
    {
        WriteSecretsFile("OTHER_KEY=keep-me\n");
        using var reading = new FileStream(_home.Paths.SecretsFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        FileOnly.Set("NEW_KEY", "added");

        Assert.Equal("added", FileOnly.Find("NEW_KEY"));
        // The reader goes on with the file as it was, never a partial one.
        Assert.Equal("OTHER_KEY=keep-me\n", new StreamReader(reading).ReadToEnd());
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

    [Theory]
    [InlineData(null, "NEW=value\n")]
    [InlineData("OTHER=keep", "OTHER=keep\nNEW=value\n")]
    [InlineData("OTHER=keep\n# NEW=commented\n", "OTHER=keep\n# NEW=commented\nNEW=value\n")]
    [InlineData("# top\nNEW=old\nOTHER=keep\n", "# top\nNEW=value\nOTHER=keep\n")]
    [InlineData("NEW=old\nOTHER=keep\nNEW=older\n", "NEW=value\nOTHER=keep\n")]
    [InlineData("  NEW = old  \nOTHER=keep\n", "NEW=value\nOTHER=keep\n")]
    [InlineData("OTHER=keep\r\nNEW=old\r\n", "OTHER=keep\r\nNEW=value\r\n")]
    public void Setting_a_secret_replaces_the_line_that_holds_it_or_adds_one_and_keeps_the_rest(string? existing, string expected)
    {
        if (existing is not null)
        {
            WriteSecretsFile(existing);
        }

        FileOnly.Set("NEW", "value");

        Assert.Equal(expected, File.ReadAllText(_home.Paths.SecretsFile));
        Assert.Equal("value", FileOnly.Find("NEW"));
    }

    [Theory]
    [InlineData("NEW=old\nOTHER=keep\n", "OTHER=keep\n", true)]
    [InlineData("NEW=old\nOTHER=keep\nNEW=older\n", "OTHER=keep\n", true)]
    [InlineData("# NEW=commented\nOTHER=keep\n", "# NEW=commented\nOTHER=keep\n", false)]
    [InlineData("NEW=old\n", "", true)]
    public void Removing_a_secret_takes_every_line_that_holds_it_and_says_whether_there_was_one(string existing, string expected, bool found)
    {
        WriteSecretsFile(existing);

        Assert.Equal(found, FileOnly.Remove("NEW"));

        Assert.Equal(expected, File.ReadAllText(_home.Paths.SecretsFile));
        Assert.Null(FileOnly.Find("NEW"));
    }

    [Fact]
    public void Removing_a_secret_that_is_not_there_does_not_make_a_file()
    {
        Assert.False(FileOnly.Remove("NEW"));

        Assert.False(File.Exists(_home.Paths.SecretsFile));
    }

    [Fact]
    public void An_environment_variable_is_told_from_a_line_of_the_file()
    {
        WriteSecretsFile("FROM_FILE=a-value\n");
        var secrets = new Secrets(_home.Paths, name => name == "FROM_ENVIRONMENT" ? "a-value" : name == "BLANK" ? "  " : null);

        Assert.True(secrets.IsFromEnvironment("FROM_ENVIRONMENT"));
        Assert.False(secrets.IsFromEnvironment("FROM_FILE"));
        Assert.False(secrets.IsFromEnvironment("BLANK"));
    }

    [Fact]
    public void A_write_that_fails_leaves_no_copy_of_the_secrets_beside_the_file()
    {
        // A folder where the file belongs cannot be written over, on any system.
        Directory.CreateDirectory(_home.Paths.SecretsFile);

        Assert.ThrowsAny<Exception>(() => FileOnly.Set("NEW", "value"));

        Assert.False(File.Exists(_home.Paths.SecretsFile + ".tmp"));
    }

    [Fact]
    public void Secrets_set_at_the_same_moment_are_all_kept()
    {
        var names = Enumerable.Range(0, 24).Select(number => $"KEY_{number}").ToList();

        Parallel.ForEach(names, name => FileOnly.Set(name, $"value-of-{name}"));

        Assert.All(names, name => Assert.Equal($"value-of-{name}", FileOnly.Find(name)));
        Assert.False(File.Exists(_home.Paths.SecretsFile + ".tmp"));
    }

    [Fact]
    public void On_Linux_a_secret_that_is_set_is_readable_only_by_the_owner()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes do not exist on Windows.");
            return;
        }

        WriteSecretsFile("OTHER_KEY=keep-me\n");
        File.SetUnixFileMode(_home.Paths.SecretsFile, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherRead);

        FileOnly.Set("NEW", "value");

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(_home.Paths.SecretsFile));
    }

    private void WriteSecretsFile(string content)
    {
        Directory.CreateDirectory(_home.Paths.ConfigDirectory);
        File.WriteAllText(_home.Paths.SecretsFile, content);
    }
}
