namespace Enkidu.Core.Tests;

public sealed class VaultTests : IDisposable
{
    private const string Password = "correct-horse-battery";

    private readonly TemporaryHome _home = new();

    public void Dispose() => _home.Dispose();

    private Vault Vault => new(_home.Paths);

    private Secrets Secrets => new(_home.Paths, _ => null);

    [Fact]
    public void An_entry_is_read_back_as_it_was_stored_replaced_by_name_and_removed()
    {
        Vault.Set("github", "https://github.com", "alice", "first-password");
        Vault.Set("forum", "https://forum.example.com", "alice@example.com", "other-password");
        Vault.Set("github", "https://github.com", "bob", Password);

        var listed = Vault.Entries();
        var removed = Vault.Remove("forum");
        var again = Vault.Remove("forum");

        Assert.Equal(
            [
                new VaultEntry("forum", "https://forum.example.com", "alice@example.com", "other-password"),
                new VaultEntry("github", "https://github.com", "bob", Password),
            ],
            listed);
        Assert.True(removed);
        Assert.False(again);
        Assert.Equal(["github"], Vault.Entries().Select(entry => entry.Name));
        Assert.DoesNotContain("first-password", File.ReadAllText(_home.Paths.VaultFile));
    }

    [Theory]
    [InlineData("pa ss\"word'with\\marks")]
    [InlineData(" #starts: with a space ")]
    [InlineData("pässwörd-ünïcode-€")]
    [InlineData("null-~-{}[]&*!|>%@`")]
    public void A_password_of_any_printable_characters_comes_back_exactly_and_the_files_own_text_is_blanked(string password)
    {
        Vault.Set("site", "https://example.com", "null", password);

        var entry = Assert.Single(Vault.Entries());
        var shown = Secrets.Redact(File.ReadAllText(_home.Paths.VaultFile));

        Assert.Equal(password, entry.Password);
        Assert.Equal("null", entry.Username);
        Assert.Contains("[secret removed]", shown);
        Assert.DoesNotContain(password, shown);
    }

    [Theory]
    [InlineData("https://GitHub.com/login?next=%2F", "https://github.com")]
    [InlineData("https://example.com:443/", "https://example.com")]
    [InlineData("https://example.com:8443", "https://example.com:8443")]
    [InlineData("https://bücher.example/login", "https://xn--bcher-kva.example")]
    [InlineData("http://localhost:5000/login", "http://localhost:5000")]
    [InlineData("http://127.0.0.1:5000", "http://127.0.0.1:5000")]
    [InlineData("http://[::1]:5000", "http://[::1]:5000")]
    public void A_site_is_kept_as_its_scheme_host_and_port(string typed, string kept)
    {
        var entry = Vault.Set("site", typed, "alice", Password);

        Assert.Equal(kept, entry.Site);
    }

    [Theory]
    [InlineData("github.com")]
    [InlineData("http://github.com")]
    [InlineData("ftp://github.com")]
    [InlineData("https://github.com@evil.example")]
    [InlineData("file:///etc/passwd")]
    [InlineData("")]
    public void A_site_that_is_not_a_secure_address_is_refused(string site)
    {
        Assert.Throws<ArgumentException>(() => Vault.Set("site", site, "alice", Password));

        Assert.False(File.Exists(_home.Paths.VaultFile));
    }

    [Theory]
    [InlineData("Bad Name", "alice", Password)]
    [InlineData("site", " ", Password)]
    [InlineData("site", "alice\nbob", Password)]
    [InlineData("site", "alice", "seven77")]
    [InlineData("site", "alice", "two\nlines-of-it")]
    public void A_name_username_or_password_that_will_not_do_is_refused_without_repeating_the_password(
        string name, string username, string password)
    {
        var refused = Assert.Throws<ArgumentException>(() => Vault.Set(name, "https://example.com", username, password));

        Assert.DoesNotContain(password, refused.Message);
        Assert.False(File.Exists(_home.Paths.VaultFile));
    }

    [Theory]
    // As written, then as RFC 3986, a posted form, encodeURIComponent, JSON and single-quoted YAML would have it.
    [InlineData("p@ss w*rd~'x\"\\")]
    [InlineData("p%40ss%20w%2Ard~%27x%22%5C")]
    [InlineData("p%40ss+w*rd%7E%27x%22%5C")]
    [InlineData("p%40ss%20w*rd~'x%22%5C")]
    [InlineData("p%40ss%20w%2ard~%27x%22%5c")]
    [InlineData("p@ss w*rd~'x\\\"\\\\")]
    [InlineData("p@ss w*rd~''x\"\\")]
    // JSON as .NET writes it unless told otherwise.
    [InlineData("p@ss w*rd~\\u0027x\\u0022\\\\")]
    // The same, written as JSON once more, as a server that records its calls writes the code it was sent.
    [InlineData(@"p@ss w*rd~\\u0027x\\u0022\\\\")]
    public void A_vault_password_is_blanked_in_the_forms_a_page_or_a_server_would_give_it(string form)
    {
        Vault.Set("site", "https://example.com", "alice", "p@ss w*rd~'x\"\\");

        Assert.Equal("before [secret removed] after", Secrets.Redact($"before {form} after"));
    }

    [Theory]
    // A page snapshot makes one space of a run of them and drops those at the ends, and may quote what is left.
    [InlineData("  Trial-two  spaces ", "Trial-two spaces")]
    [InlineData("Trial-\"a\"  \u00a0b\u00adc\u200bd", "Trial-\\\"a\\\" bcd")]
    // The browser server writes its own code as JavaScript, between single quotes.
    [InlineData("Trial-a'b\"c\\d", "Trial-a\\'b\"c\\\\d")]
    public void A_vault_password_is_blanked_as_a_snapshot_and_the_browser_servers_code_write_it(string password, string shown)
    {
        Vault.Set("site", "https://example.com", "alice", password);

        Assert.Equal("before [secret removed] after", Secrets.Redact($"before {shown} after"));
    }

    [Fact]
    public void A_password_that_begins_another_leaves_none_of_the_longer_one_showing()
    {
        Vault.Set("a-short", "https://example.com", "alice", "summer-2026");
        Vault.Set("b-long", "https://example.org", "alice", "summer-2026-extra");

        Assert.Equal("[secret removed] [secret removed]", Secrets.Redact("summer-2026-extra summer-2026"));
    }

    [Fact]
    public void Without_a_vault_file_and_with_an_empty_one_there_are_no_entries()
    {
        var missing = Vault.Entries();
        Vault.Set("site", "https://example.com", "alice", Password);
        Vault.Remove("site");

        Assert.Empty(missing);
        Assert.Empty(Vault.Entries());
        Assert.Equal(Password, Secrets.Redact(Password));
    }

    [Theory]
    [InlineData("entries: [")]
    [InlineData("entries:\n  site: {site: \"https://example.com\", username: \"alice\"}\n")]
    public void A_file_that_cannot_be_read_stops_the_blanking_rather_than_letting_text_through(string content)
    {
        Directory.CreateDirectory(_home.Paths.ConfigDirectory);
        File.WriteAllText(_home.Paths.VaultFile, content);

        Assert.Throws<InvalidDataException>(() => Secrets.Redact("anything"));
    }

    [Fact]
    public void The_file_is_for_its_owner_alone_and_apart_from_the_home_folder()
    {
        Vault.Set("site", "https://example.com", "alice", Password);

        Assert.Equal(_home.Paths.ConfigDirectory, Path.GetDirectoryName(_home.Paths.VaultFile));
        Assert.False(File.Exists(_home.Paths.VaultFile + ".tmp"));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(_home.Paths.VaultFile));
        }
    }
}
