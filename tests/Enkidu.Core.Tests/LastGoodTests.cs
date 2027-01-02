using Enkidu.Core.Diagnosis;
using Enkidu.Core.Mcp;

namespace Enkidu.Core.Tests;

public sealed class LastGoodTests : IDisposable
{
    private const string Good = "timezone: UTC\n";

    private const string Broken = "timezone: Nowhere/Town\n";

    private readonly TemporaryHome _home = new();

    public LastGoodTests() => HomeBootstrap.Run(_home.Paths);

    public void Dispose() => _home.Dispose();

    [Theory]
    [InlineData("config.yaml")]
    [InlineData("policies/default.yaml")]
    [InlineData("spaces/work/policy.yaml")]
    [InlineData("spaces/work/agents/writer/policy.yaml")]
    public void A_copy_is_kept_of_a_file_that_reads_and_not_of_one_that_does_not(string file)
    {
        var good = file == "config.yaml" ? Good : "tools:\n  shell: deny\n";
        Write(file, good);
        LastGood.Keep(_home.Paths);
        Write(file, "prot: [\n");

        LastGood.Keep(_home.Paths);

        Assert.Equal(good, File.ReadAllText(Copy(file)));
    }

    [Theory]
    [InlineData("config.yaml", Good, Broken)]
    [InlineData("policies/default.yaml", "tools:\n  shell: deny\n", "tools:\n  shell: maybe\n")]
    [InlineData("spaces/work/policy.yaml", "tools:\n  shell: deny\n", "tools:\n  shell: maybe\n")]
    public void A_repair_puts_the_last_copy_back_and_keeps_the_broken_file_beside_it(string file, string good, string broken)
    {
        Write(file, good);
        LastGood.Keep(_home.Paths);
        Write(file, broken);

        var finding = Assert.Single(Doctor.Examine(_home.Paths));
        var untouched = File.ReadAllText(At(file));
        finding.Repair!.Apply();

        Assert.Equal(broken, untouched);
        Assert.Contains("last worked", finding.Repair.Description);
        Assert.Contains($"+ {good.TrimEnd().Split('\n')[^1]}", finding.Repair.Change);
        Assert.Equal(good, File.ReadAllText(At(file)));
        Assert.Equal(broken, File.ReadAllText(Assert.Single(SetAside(file))));
        Assert.Empty(Doctor.Examine(_home.Paths));
    }

    [Theory]
    [InlineData("config.yaml", false)]
    [InlineData("config.yaml", true)]
    [InlineData("policies/default.yaml", false)]
    public void With_no_copy_that_can_be_read_the_default_is_put_in_its_place(string file, bool unreadableCopy)
    {
        Write(file, "prot: [\n");
        if (unreadableCopy)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Copy(file))!);
            File.WriteAllText(Copy(file), "setting_of_a_later_version: 1\n");
        }

        var repair = Assert.Single(Doctor.Examine(_home.Paths)).Repair!;
        repair.Apply();

        Assert.Contains("default", repair.Description);
        Assert.Equal(unreadableCopy, repair.Description.Contains("cannot be read", StringComparison.Ordinal));
        Assert.Equal("prot: [\n", File.ReadAllText(Assert.Single(SetAside(file))));
        Assert.True(File.Exists(At(file)));
        Assert.Empty(Doctor.Examine(_home.Paths));
    }

    // Taking the file away would loosen the rules it held.
    [Theory]
    [InlineData("spaces/work/policy.yaml")]
    [InlineData("agents/writer/policy.yaml")]
    public void A_space_or_agent_policy_with_no_copy_is_only_reported(string file)
    {
        Write(file, "prot: [\n");

        Assert.Null(Assert.Single(Doctor.Examine(_home.Paths)).Repair);
    }

    [Fact]
    public void Saving_a_setting_or_turning_the_browser_on_keeps_a_copy()
    {
        EnkiduConfig.SaveTimeZone(_home.Paths, "UTC");

        Assert.Equal(File.ReadAllText(_home.Paths.ConfigFile), File.ReadAllText(Copy("config.yaml")));

        BrowserServer.TurnOn(_home.Paths, confined: false);

        Assert.Equal(File.ReadAllText(_home.Paths.PolicyFile), File.ReadAllText(Copy("policies/default.yaml")));
    }

    private string At(string file) => Path.Combine(_home.Paths.Home, file);

    private string Copy(string file) => Path.Combine(_home.Paths.StateDirectory, "last-good", file);

    private string[] SetAside(string file) =>
        Directory.GetFiles(Path.GetDirectoryName(At(file))!, $"{Path.GetFileName(file)}.broken-*");

    private void Write(string file, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(file))!);
        File.WriteAllText(At(file), content);
    }
}
