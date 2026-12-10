using Enkidu.Core.CustomTools;

namespace Enkidu.Core.Tests;

public sealed class TrustedToolsTests : IDisposable
{
    private readonly TemporaryStore _store = new();
    private readonly TrustedTools _trusted;

    public TrustedToolsTests() => _trusted = new TrustedTools(_store.Database, TimeProvider.System);

    public void Dispose() => _store.Dispose();

    [Fact]
    public void A_tool_is_trusted_only_as_it_was_when_the_user_said_so()
    {
        Assert.Null(_trusted.Find(null, "lookup"));

        _trusted.Trust(null, "lookup", "aaa");
        Assert.Equal("aaa", _trusted.Find(null, "lookup"));

        _trusted.Trust(null, "lookup", "bbb");
        Assert.Equal("bbb", _trusted.Find(null, "lookup"));
    }

    [Fact]
    public void A_space_tool_and_a_global_tool_of_one_name_are_trusted_separately()
    {
        _trusted.Trust(null, "lookup", "global");
        _trusted.Trust("billing", "lookup", "billing");

        Assert.Equal("global", _trusted.Find(null, "lookup"));
        Assert.Equal("billing", _trusted.Find("billing", "lookup"));
        Assert.Null(_trusted.Find("jobs", "lookup"));
    }
}
