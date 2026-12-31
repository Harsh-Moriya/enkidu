using Enkidu.Core.Mcp;

namespace Enkidu.Core.Tests;

public sealed class BrowserServerTests : IDisposable
{
    private readonly TemporaryHome _home = new();

    private string Folder => Path.Combine(_home.Paths.FilesDirectory, ".browser");

    public void Dispose() => _home.Dispose();

    [Fact]
    public void A_new_home_gets_the_folder_the_server_and_the_rules_and_keeps_the_rest_of_its_policy()
    {
        var added = BrowserServer.TurnOn(_home.Paths, confined: true);

        Assert.True(added.Server);
        Assert.True(added.Rules);
        Assert.True(Directory.Exists(Folder));
        var scan = McpConfig.Scan(_home.Paths, space: null);
        Assert.Empty(scan.Problems);
        Assert.Equal(BrowserServer.Name, Assert.Single(scan.Servers).Name);
        var entry = McpConfig.Entry(_home.Paths, null, BrowserServer.Name)!;
        Assert.Equal("playwright-mcp", entry.Command);
        Assert.Equal(
            [
                "--headless", "--isolated", "--browser", "chrome", "--no-sandbox", "--snapshot-mode", "none", "--console-level", "error",
                "--output-dir", Folder, "--output-max-size", "104857600",
            ],
            entry.Args);
        Assert.True(entry.Network);
        Assert.Equal([Folder], entry.Folders);
        // Looking at the open page runs; anything that changes it is still asked about, and the model's own code never runs.
        foreach (var tool in new[] { "browser_snapshot", "browser_find", "browser_take_screenshot", "browser_wait_for" })
        {
            Assert.Equal(ToolRule.Allow, Policy.RuleFor(_home.Paths, $"browser__{tool}").Rule);
        }

        Assert.Equal(ToolRule.Ask, Policy.RuleFor(_home.Paths, "browser__browser_navigate").Rule);
        Assert.Equal(ToolRule.Deny, Policy.RuleFor(_home.Paths, "browser__browser_evaluate").Rule);
        Assert.Equal(ToolRule.Deny, Policy.RuleFor(_home.Paths, "browser__browser_run_code_unsafe").Rule);
        // The policy a new home starts with is there too, not only the lines of the browser.
        Assert.Equal(ToolRule.Allow, Policy.RuleFor(_home.Paths, "read_file").Rule);
    }

    // Chrome's own sandbox is what stands around it where Enkidu has none.
    [Fact]
    public void Without_a_sandbox_of_its_own_enkidu_leaves_Chromes_on()
    {
        BrowserServer.TurnOn(_home.Paths, confined: false);

        Assert.DoesNotContain("--no-sandbox", McpConfig.Entry(_home.Paths, null, BrowserServer.Name)!.Args!);
    }

    [Fact]
    public void A_server_and_a_rule_the_user_wrote_are_left_as_they_are()
    {
        HomeBootstrap.Run(_home.Paths);
        const string Own = "servers:\n  browser:\n    command: \"my-browser\"\n";
        File.WriteAllText(_home.Paths.McpFile, Own);
        Policy.Save(_home.Paths.PolicyFile, "browser__browser_snapshot", ToolRule.Ask);

        var added = BrowserServer.TurnOn(_home.Paths, confined: true);

        Assert.False(added.Server);
        Assert.Equal(Own, File.ReadAllText(_home.Paths.McpFile));
        Assert.Equal(ToolRule.Ask, Policy.RuleFor(_home.Paths, "browser__browser_snapshot").Rule);
        Assert.False(BrowserServer.TurnOn(_home.Paths, confined: true).Rules);
    }
}
