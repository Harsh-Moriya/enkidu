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
}
