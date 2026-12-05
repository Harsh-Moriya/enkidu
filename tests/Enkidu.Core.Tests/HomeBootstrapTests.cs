namespace Enkidu.Core.Tests;

public sealed class HomeBootstrapTests : IDisposable
{
    private readonly TemporaryHome _home = new();

    public void Dispose() => _home.Dispose();

    [Fact]
    public void First_run_creates_the_home_folder()
    {
        HomeBootstrap.Run(_home.Paths);

        Assert.True(File.Exists(_home.Paths.ConfigFile));
        Assert.True(File.Exists(Path.Combine(_home.Paths.Home, "USER.md")));
        Assert.True(File.Exists(Path.Combine(_home.Paths.Home, "ENKIDU.md")));
        Assert.True(Directory.Exists(_home.Paths.StateDirectory));
    }

    [Fact]
    public async Task The_config_and_token_can_be_read_while_a_first_start_creates_them()
    {
        var cancellation = TestContext.Current.CancellationToken;
        // The collision is a matter of timing, so it is given many chances to happen.
        for (var round = 0; round < 200; round++)
        {
            using var home = new TemporaryHome();
            var secrets = new Secrets(home.Paths, _ => null);
            var done = false;
            var client = Task.Run(() =>
            {
                while (!Volatile.Read(ref done))
                {
                    EnkiduConfig.Load(home.Paths);
                    secrets.Find(Secrets.ApiTokenName);
                }
            }, cancellation);

            HomeBootstrap.Run(home.Paths);
            secrets.GetOrCreateApiToken();
            await Task.Delay(1, cancellation);
            Volatile.Write(ref done, true);
            await client;
        }
    }

    [Fact]
    public void Running_again_keeps_edits_and_restores_only_what_is_missing()
    {
        HomeBootstrap.Run(_home.Paths);
        var user = Path.Combine(_home.Paths.Home, "USER.md");
        var instructions = Path.Combine(_home.Paths.Home, "ENKIDU.md");
        File.WriteAllText(user, "mine");
        File.Delete(instructions);

        HomeBootstrap.Run(_home.Paths);

        Assert.Equal("mine", File.ReadAllText(user));
        Assert.True(File.Exists(instructions));
    }
}
