using Enkidu.Contracts;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tests;

public sealed class ClaudeCliTests : IDisposable
{
    private static readonly string Name = OperatingSystem.IsWindows() ? "claude.exe" : "claude";

    private readonly string _root = Directory.CreateTempSubdirectory("enkidu-cli-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void The_program_is_found_on_the_path()
    {
        var folder = Install("elsewhere");

        Assert.Equal(Path.Combine(folder, Name), ClaudeCli.Find(null, OnPath(folder), Home()));
    }

    [Theory]
    [InlineData(".local", "bin")]
    [InlineData(".claude", "local")]
    public void The_usual_install_folders_are_looked_in_when_the_path_does_not_hold_it(string first, string second)
    {
        var home = Home();
        var folder = Install(Path.Combine("home", first, second));

        Assert.Equal(Path.Combine(folder, Name), ClaudeCli.Find(null, OnPath(), home));
    }

    [Fact]
    public void Blanks_and_spaces_in_the_path_are_ignored_and_an_empty_setting_counts_as_none()
    {
        var folder = Install("elsewhere");
        var untidy = $";;  {folder}  ;";

        Assert.Equal(Path.Combine(folder, Name), ClaudeCli.Find("", name => name == "PATH" ? untidy.Replace(';', Path.PathSeparator) : null, Home()));
    }

    [Fact]
    public void A_configured_path_is_used_alone_so_a_wrong_one_is_not_hidden_by_another_install()
    {
        var found = Install("elsewhere");
        var configured = Path.Combine(_root, "custom", Name);
        Directory.CreateDirectory(Path.GetDirectoryName(configured)!);

        Assert.Null(ClaudeCli.Find(configured, OnPath(found), Home()));

        File.WriteAllText(configured, "");

        Assert.Equal(configured, ClaudeCli.Find(configured, OnPath(found), Home()));
    }

    [Fact]
    public void Nothing_is_found_when_nothing_is_installed()
    {
        Assert.Null(ClaudeCli.Find(null, OnPath(), Home()));
    }

    [Fact]
    public void The_error_for_a_missing_program_says_what_to_set()
    {
        Assert.Equal(TurnErrorCodes.ProviderNotInstalled, ClaudeCli.NotInstalled(null).Code);
        Assert.Contains("claude.path", ClaudeCli.NotInstalled(null).Message);
        Assert.Contains("claude.path", ClaudeCli.NotInstalled("").Message);
        Assert.Contains(@"C:\gone\claude.exe", ClaudeCli.NotInstalled(@"C:\gone\claude.exe").Message);
    }

    private string Home() => Path.Combine(_root, "home");

    private string Install(string folder)
    {
        var path = Path.Combine(_root, folder);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, Name), "");
        return path;
    }

    private static Func<string, string?> OnPath(params string[] folders) =>
        name => name == "PATH" ? string.Join(Path.PathSeparator, folders) : null;
}
