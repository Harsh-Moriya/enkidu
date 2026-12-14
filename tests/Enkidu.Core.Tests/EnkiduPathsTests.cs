namespace Enkidu.Core.Tests;

public class EnkiduPathsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void Unset_overrides_fall_back_to_the_user_folders(string? value)
    {
        var paths = EnkiduPaths.Resolve(_ => value);

        Assert.True(Path.IsPathFullyQualified(paths.Home));
        Assert.Equal(".enkidu", Path.GetFileName(paths.Home));
        Assert.True(Path.IsPathFullyQualified(paths.ConfigDirectory));
        Assert.Equal("enkidu", Path.GetFileName(paths.ConfigDirectory));
    }

    [Fact]
    public void Environment_variables_override_both_folders_and_become_absolute()
    {
        var paths = EnkiduPaths.Resolve(name => name switch
        {
            "ENKIDU_HOME" => "my-home",
            "ENKIDU_CONFIG_DIR" => "my-config",
            _ => null,
        });

        Assert.Equal(Path.GetFullPath("my-home"), paths.Home);
        Assert.Equal(Path.GetFullPath("my-config"), paths.ConfigDirectory);
    }

    [Theory]
    [InlineData("files", true)]
    [InlineData("files/report/summary.txt", true)]
    [InlineData("spaces/work/files", true)]
    [InlineData("spaces/work/files/digest/out.txt", true)]
    [InlineData("spaces/work/SPACE.md", false)]
    [InlineData("spaces/work/knowledge/files/x.md", false)]
    [InlineData("spaces/files", false)]
    [InlineData("filesystem/x.txt", false)]
    [InlineData("knowledge/files/x.md", false)]
    [InlineData("policies/default.yaml", false)]
    [InlineData("", false)]
    public void Only_the_files_folders_of_the_home_folder_are_files_folders(string relative, bool expected)
    {
        var paths = new EnkiduPaths(Path.GetFullPath("enkidu-home"), Path.GetFullPath("enkidu-config"));

        Assert.Equal(expected, paths.IsInFiles(Path.GetFullPath(Path.Combine(paths.Home, relative))));
    }

    [Fact]
    public void A_folder_named_files_outside_the_home_folder_is_not_a_files_folder()
    {
        var paths = new EnkiduPaths(Path.GetFullPath("enkidu-home"), Path.GetFullPath("enkidu-config"));

        Assert.False(paths.IsInFiles(Path.GetFullPath("files")));
        Assert.False(paths.IsInFiles(Path.Combine(paths.ConfigDirectory, "files")));
        Assert.Equal(Path.Combine(paths.Home, "files"), paths.FilesDirectoryOf(null));
        Assert.Equal(Path.Combine(paths.Home, "spaces", "work", "files"), paths.FilesDirectoryOf("work"));
    }
}
