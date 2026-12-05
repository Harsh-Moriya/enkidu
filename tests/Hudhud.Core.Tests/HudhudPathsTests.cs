namespace Hudhud.Core.Tests;

public class HudhudPathsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void Unset_overrides_fall_back_to_the_user_folders(string? value)
    {
        var paths = HudhudPaths.Resolve(_ => value);

        Assert.True(Path.IsPathFullyQualified(paths.Home));
        Assert.Equal(".hudhud", Path.GetFileName(paths.Home));
        Assert.True(Path.IsPathFullyQualified(paths.ConfigDirectory));
        Assert.Equal("hudhud", Path.GetFileName(paths.ConfigDirectory));
    }

    [Fact]
    public void Environment_variables_override_both_folders_and_become_absolute()
    {
        var paths = HudhudPaths.Resolve(name => name switch
        {
            "HUDHUD_HOME" => "my-home",
            "HUDHUD_CONFIG_DIR" => "my-config",
            _ => null,
        });

        Assert.Equal(Path.GetFullPath("my-home"), paths.Home);
        Assert.Equal(Path.GetFullPath("my-config"), paths.ConfigDirectory);
    }
}
