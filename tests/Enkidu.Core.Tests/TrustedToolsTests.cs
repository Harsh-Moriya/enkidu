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

    [Fact]
    public void Only_the_version_the_user_was_asked_about_can_be_trusted_by_their_yes()
    {
        _trusted.Ask(null, "lookup", "shown");

        Assert.False(_trusted.Accept(null, "lookup", "other"));
        Assert.False(_trusted.Accept("billing", "lookup", "shown"));
        Assert.Null(_trusted.Find(null, "lookup"));
        Assert.True(_trusted.Accept(null, "lookup", "shown"));
        Assert.Equal("shown", _trusted.Find(null, "lookup"));
        // One yes is one trust: it is not there for the next time the folder changes.
        Assert.False(_trusted.Accept(null, "lookup", "shown"));
    }

    [Fact]
    public void A_question_about_a_space_tool_is_kept_and_withdrawn_for_that_space()
    {
        _trusted.Ask("billing", "lookup", "shown");
        Assert.False(_trusted.Accept(null, "lookup", "shown"));
        Assert.True(_trusted.Accept("billing", "lookup", "shown"));
        Assert.False(_trusted.Accept("billing", "lookup", "shown"));

        _trusted.Ask("billing", "lookup", "again");
        _trusted.Withdraw("billing", "lookup");
        Assert.False(_trusted.Accept("billing", "lookup", "again"));
    }

    [Fact]
    public void A_question_that_is_no_longer_open_trusts_nothing()
    {
        _trusted.Ask(null, "lookup", "shown");
        _trusted.Withdraw(null, "lookup");

        Assert.False(_trusted.Accept(null, "lookup", "shown"));
    }
}
