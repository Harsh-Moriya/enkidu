using Enkidu.Core.CustomTools;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tests;

public sealed class ProviderTableTests : IDisposable
{
    private readonly TemporaryHome _home = new();

    public static TheoryData<string> Providers => [.. ProviderTable.All.Where(provider => provider.KeyName is not null).Select(provider => provider.Name)];

    public void Dispose() => _home.Dispose();

    [Fact]
    public void OpenRouter_is_in_the_table()
    {
        Assert.Equal("OPENROUTER_API_KEY", ProviderTable.Find("openrouter")?.KeyName);
        Assert.Null(ProviderTable.Find("nothing"));
    }

    // Each provider the table gets is held to this, so that none can be added and left out of what keeps keys from a tool.
    [Theory]
    [MemberData(nameof(Providers))]
    public void The_key_of_a_provider_cannot_be_given_to_a_tool_or_a_server(string provider)
    {
        var keyName = ProviderTable.Find(provider)!.KeyName!;

        Assert.True(ProviderTable.IsKeyName(keyName));
        Assert.False(CustomToolLibrary.IsSecretName(keyName));
        Assert.True(CustomToolLibrary.IsSecretName("SOME_OTHER_KEY"));
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void The_key_of_a_provider_is_kept_from_the_shell_and_taken_out_of_output_wherever_it_is_set(string provider)
    {
        var keyName = ProviderTable.Find(provider)!.KeyName!;
        var secrets = new Secrets(_home.Paths, name => name == keyName ? "sk-from-the-environment" : null);

        Assert.Contains(keyName, secrets.Names());
        Assert.Equal("a [secret removed] b", secrets.Redact("a sk-from-the-environment b"));
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void The_key_of_a_provider_set_in_the_file_is_taken_out_of_output(string provider)
    {
        var secrets = new Secrets(_home.Paths, _ => null);
        secrets.Set(ProviderTable.Find(provider)!.KeyName!, "sk-from-the-file");

        Assert.Equal("[secret removed]", secrets.Redact("sk-from-the-file"));
    }

    [Theory]
    [InlineData("sk-or-v1-0123456789abcdef", null)]
    [InlineData("12345678", null)]
    [InlineData("1234567", "at least 8")]
    [InlineData("", "at least 8")]
    [InlineData("\"sk-or-v1-0123456789\"", "without quotes")]
    [InlineData("'sk-or-v1-0123456789'", "without quotes")]
    [InlineData("sk-or-v1 0123456789", "no spaces")]
    [InlineData("sk-or-v1-01234\n56789", "no spaces")]
    [InlineData("sk-or-v1-0123456789é", "plain ASCII")]
    public void A_key_is_checked_before_it_is_stored(string key, string? problem)
    {
        var found = ProviderTable.KeyProblem(key);

        if (problem is null)
        {
            Assert.Null(found);
        }
        else
        {
            Assert.Contains(problem, found);
        }
    }

    [Fact]
    public void A_key_longer_than_any_key_is_refused()
    {
        Assert.Null(ProviderTable.KeyProblem(new string('k', 512)));
        Assert.Contains("at most 512", ProviderTable.KeyProblem(new string('k', 513)));
    }
}
