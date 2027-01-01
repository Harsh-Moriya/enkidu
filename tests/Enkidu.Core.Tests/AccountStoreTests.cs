using Enkidu.Core.Accounts;
using ModelContextProtocol.Authentication;

namespace Enkidu.Core.Tests;

public sealed class AccountStoreTests : IDisposable
{
    private readonly TemporaryHome _home = new();

    public void Dispose() => _home.Dispose();

    [Fact]
    public void Sign_ins_renewed_at_the_same_moment_are_all_kept()
    {
        var store = new AccountStore(_home.Paths);
        var addresses = Enumerable.Range(0, 24).Select(number => new Uri($"https://service{number}.example/mcp")).ToArray();

        Parallel.ForEach(
            addresses,
            new ParallelOptions { MaxDegreeOfParallelism = 8 },
            address => new AccountStore(_home.Paths).Save(address, new TokenContainer { TokenType = "Bearer", AccessToken = address.Host, ObtainedAt = DateTimeOffset.UnixEpoch }));

        Assert.All(addresses, address => Assert.Equal(address.Host, store.Find(address)?.Tokens.AccessToken));
        // A sign-in is held under one address and is not given to another.
        Assert.Null(store.Find(new Uri("https://service0.example/other")));
    }

    [Fact]
    public void An_ended_sign_in_is_told_of_once_until_it_is_signed_in_to_again()
    {
        var told = new List<string>();
        var store = new AccountStore(_home.Paths, told.Add);
        var address = new Uri("https://service.example/mcp");
        var tokens = new TokenContainer { TokenType = "Bearer", AccessToken = "a", ObtainedAt = DateTimeOffset.UnixEpoch };
        store.Save(address, tokens);

        store.End(address);
        store.End(address);
        store.Save(address, tokens);
        store.End(address);

        Assert.Equal([address.AbsoluteUri, address.AbsoluteUri], told);
    }
}
