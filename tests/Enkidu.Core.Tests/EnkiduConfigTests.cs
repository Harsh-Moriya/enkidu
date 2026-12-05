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

    [Theory]
    [InlineData(1)]
    [InlineData(65535)]
    public void The_lowest_and_highest_ports_are_accepted(int port)
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.ConfigFile, $"service:\n  port: {port}");

        Assert.Equal(port, EnkiduConfig.Load(_home.Paths).ServicePort);
    }

    [Theory]
    [InlineData("service:\n  port: 0")]
    [InlineData("service:\n  port: 65536")]
    [InlineData("service:\n  port: soon")]
    [InlineData("service:\n  prot: 5123")]
    [InlineData("service: [")]
    public void Bad_settings_are_reported_with_the_file_name(string yaml)
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.ConfigFile, yaml);

        var exception = Assert.Throws<InvalidDataException>(() => EnkiduConfig.Load(_home.Paths));

        Assert.Contains(_home.Paths.ConfigFile, exception.Message);
    }
}
