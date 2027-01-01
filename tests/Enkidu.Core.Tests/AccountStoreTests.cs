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
}
