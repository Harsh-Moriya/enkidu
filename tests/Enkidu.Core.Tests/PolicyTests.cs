namespace Enkidu.Core.Tests;

public sealed class PolicyTests : IDisposable
{
    private readonly TemporaryHome _home = new();

    public PolicyTests() => HomeBootstrap.Run(_home.Paths);

    public void Dispose() => _home.Dispose();

    [Theory]
    [InlineData("read_file", ToolRule.Allow)]
    [InlineData("web_search", ToolRule.Allow)]
    [InlineData("write_file", ToolRule.Ask)]
    [InlineData("edit_file", ToolRule.Ask)]
    [InlineData("shell", ToolRule.Ask)]
    [InlineData("web_fetch", ToolRule.Ask)]
    [InlineData("send_mail", ToolRule.Ask)]
    public void A_new_home_allows_reading_and_searching_and_asks_about_everything_else(string tool, ToolRule expected) =>
        Assert.Equal(expected, Policy.RuleFor(_home.Paths, tool));

    [Theory]
    [InlineData("tools:\n  shell: allow\n", ToolRule.Allow, ToolRule.Ask)]
    [InlineData("tools:\n  shell: deny\n", ToolRule.Deny, ToolRule.Ask)]
    [InlineData("# nothing\n", ToolRule.Ask, ToolRule.Ask)]
    [InlineData(null, ToolRule.Ask, ToolRule.Ask)]
    public void The_file_as_it_is_now_decides_and_what_it_does_not_say_is_asked(string? content, ToolRule shell, ToolRule read)
    {
        Write(content);

        Assert.Equal((shell, read), (Policy.RuleFor(_home.Paths, "shell"), Policy.RuleFor(_home.Paths, "read_file")));
    }

    [Theory]
    [InlineData("tools:\n  shell: yes\n", "tools.shell")]
    [InlineData("tools:\n  shell:\n", "tools.shell")]
    [InlineData("tools:\n  shell: Allow\n", "tools.shell")]
    [InlineData("tool:\n  shell: allow\n", "line 1")]
    [InlineData("tools:\n  shell: deny\n  shell: allow\n", "duplicate key shell")]
    public void A_mistake_in_the_file_is_reported_rather_than_guessed_at(string content, string where)
    {
        Write(content);

        var problem = Assert.Throws<InvalidDataException>(() => Policy.RuleFor(_home.Paths, "read_file"));

        Assert.Contains(where, problem.Message);
        Assert.Contains(_home.Paths.PolicyFile, problem.Message);
    }

    private void Write(string? content)
    {
        if (content is null)
        {
            File.Delete(_home.Paths.PolicyFile);
        }
        else
        {
            File.WriteAllText(_home.Paths.PolicyFile, content);
        }
    }
}
