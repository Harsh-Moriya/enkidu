namespace Enkidu.Core.Tests;

public sealed class EnkiduConfigTests : IDisposable
{
    private readonly TemporaryHome _home = new();

    public void Dispose() => _home.Dispose();

    [Fact]
    public void Missing_file_and_untouched_template_give_the_default_port()
    {
        Assert.Equal(EnkiduConfig.DefaultServicePort, EnkiduConfig.Load(_home.Paths).ServicePort);

        HomeBootstrap.Run(_home.Paths);

        Assert.Equal(EnkiduConfig.DefaultServicePort, EnkiduConfig.Load(_home.Paths).ServicePort);
    }

    [Fact]
    public void Uncommenting_the_template_and_changing_the_port_takes_effect()
    {
        HomeBootstrap.Run(_home.Paths);
        var edited = File.ReadAllText(_home.Paths.ConfigFile)
            .Replace("# service:", "service:")
            .Replace($"#   port: {EnkiduConfig.DefaultServicePort}", "  port: 5123");
        File.WriteAllText(_home.Paths.ConfigFile, edited);

        Assert.Equal(5123, EnkiduConfig.Load(_home.Paths).ServicePort);
    }

    [Fact]
    public void Models_default_to_built_in_ones_until_the_template_is_changed()
    {
        HomeBootstrap.Run(_home.Paths);
        var untouched = EnkiduConfig.Load(_home.Paths);
        var edited = File.ReadAllText(_home.Paths.ConfigFile)
            .Replace("# model:", "model:")
            .Replace($"#   default: {EnkiduConfig.BuiltInDefaultModel}", "  default: openrouter:vendor/name:free")
            .Replace($"#   cheap: {EnkiduConfig.BuiltInCheapModel}", "  cheap: other:small");
        File.WriteAllText(_home.Paths.ConfigFile, edited);

        var changed = EnkiduConfig.Load(_home.Paths);

        Assert.Equal(
            (EnkiduConfig.BuiltInDefaultModel, EnkiduConfig.BuiltInCheapModel), (untouched.DefaultModel, untouched.CheapModel));
        Assert.Equal(("openrouter:vendor/name:free", "other:small"), (changed.DefaultModel, changed.CheapModel));
    }

    [Theory]
    [InlineData("", true, false)]
    [InlineData("model:\n  default: openrouter:vendor/name", true, false)]
    [InlineData("model:\n  reasoning: off", true, true)]
    [InlineData("model:\n  reasoning: default", false, false)]
    public void Only_the_built_in_model_skips_reasoning_unless_the_settings_say(string yaml, bool builtIn, bool other)
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.ConfigFile, yaml);

        var config = EnkiduConfig.Load(_home.Paths);

        Assert.Equal(
            (builtIn, other),
            (config.SkipsReasoning(EnkiduConfig.BuiltInDefaultModel), config.SkipsReasoning("openrouter:vendor/name")));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(65535)]
    public void The_lowest_and_highest_ports_are_accepted(int port)
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.ConfigFile, $"service:\n  port: {port}");

        Assert.Equal(port, EnkiduConfig.Load(_home.Paths).ServicePort);
    }

    [Fact]
    public void The_claude_program_and_extra_models_come_from_the_file_and_default_to_none()
    {
        Directory.CreateDirectory(_home.Paths.Home);

        var none = EnkiduConfig.Load(_home.Paths);
        File.WriteAllText(_home.Paths.ConfigFile, "claude:\n  path: /opt/claude\n  models: [claude-fable-5-2, other]");
        var set = EnkiduConfig.Load(_home.Paths);

        Assert.Null(none.ClaudePath);
        Assert.Empty(none.ClaudeModels!);
        Assert.Equal("/opt/claude", set.ClaudePath);
        Assert.Equal(["claude-fable-5-2", "other"], set.ClaudeModels);
    }

    [Theory]
    [InlineData("service:\n  port: 0")]
    [InlineData("claude:\n  models: [\"two words\"]")]
    [InlineData("claude:\n  models: [\"\"]")]
    [InlineData("claude:\n  pat: /opt/claude")]
    [InlineData("service:\n  port: 65536")]
    [InlineData("service:\n  port: soon")]
    [InlineData("service:\n  prot: 5123")]
    [InlineData("service: [")]
    [InlineData("model:\n  default: vendor/name")]
    [InlineData("model:\n  default: \":name\"")]
    [InlineData("model:\n  cheap: \"openrouter:\"")]
    [InlineData("model:\n  reasoning: none")]
    public void Bad_settings_are_reported_with_the_file_name(string yaml)
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.ConfigFile, yaml);

        var exception = Assert.Throws<InvalidDataException>(() => EnkiduConfig.Load(_home.Paths));

        Assert.Contains(_home.Paths.ConfigFile, exception.Message);
    }
}
