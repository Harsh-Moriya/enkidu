using System.Text.Json;
using ModelContextProtocol.Authentication;

namespace Enkidu.Core.Accounts;

/// <summary>A sign-in to another service: what it gave, and whether that no longer works.</summary>
/// <param name="Who">The address the user signed in with, where the service says it.</param>
/// <param name="Services">The parts of the account the user switched on; null where an account has no parts.</param>
/// <param name="Used">When each part was last started for a chat or a task.</param>
public sealed record Account(
    TokenContainer Tokens, bool Ended = false, string? Who = null, IReadOnlyList<string>? Services = null,
    IReadOnlyDictionary<string, DateTimeOffset>? Used = null);

/// <summary>
/// The sign-ins to other services, in <c>accounts.json</c> beside <c>secrets.env</c>, which only its owner may read.
/// Each is held under a name, which for a server signed in to is the one address its tokens are sent to.
/// </summary>
public sealed class AccountStore(EnkiduPaths paths, Action<string>? ended = null)
{
    private static readonly Lock WriteLock = new();

    public Account? Find(Uri address) => Find(address.AbsoluteUri);

    public Account? Find(string key) => All().GetValueOrDefault(key);

    /// <summary>Keeps the tokens, which also takes back that the sign-in had ended.</summary>
    public void Save(Uri address, TokenContainer tokens) => Put(address.AbsoluteUri, new Account(tokens));

    public void Put(string key, Account account) => Edit(accounts => accounts[key] = account);

    /// <summary>Changes the account, if there is one.</summary>
    public void Change(string key, Func<Account, Account> change) => Edit(accounts =>
    {
        if (accounts.TryGetValue(key, out var account))
        {
            accounts[key] = change(account);
        }
    });

    /// <summary>Notes that the sign-in no longer works, and has the user told of it the first time.</summary>
    public void End(Uri address) => End(address.AbsoluteUri);

    public void End(string key)
    {
        var first = false;
        Change(key, account =>
        {
            first = !account.Ended;
            return account with { Ended = true };
        });
        if (first)
        {
            ended?.Invoke(key);
        }
    }

    public void Remove(Uri address) => Remove(address.AbsoluteUri);

    public void Remove(string key) => Edit(accounts => accounts.Remove(key));

    /// <summary>The values that are secrets, for keeping them out of logs and out of what a model reads.</summary>
    public IEnumerable<string> Values() =>
        All().Values
            .SelectMany(account => new[] { account.Tokens.AccessToken, account.Tokens.RefreshToken, account.Tokens.ClientSecret })
            .OfType<string>();

    /// <summary>The store as the MCP client asks it for one server's tokens.</summary>
    public ITokenCache TokensFor(Uri address) => new Kept(this, address);

    /// <summary>The line at which the file stops being readable; null when it is read, or is not there.</summary>
    internal long? DamagedLine()
    {
        if (!File.Exists(paths.AccountsFile))
        {
            return null;
        }

        try
        {
            JsonSerializer.Deserialize<Dictionary<string, Account>>(SharedFile.ReadAllText(paths.AccountsFile));
            return null;
        }
        catch (JsonException exception)
        {
            return (exception.LineNumber ?? 0) + 1;
        }
    }

    private Dictionary<string, Account> All()
    {
        if (!File.Exists(paths.AccountsFile))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, Account>>(SharedFile.ReadAllText(paths.AccountsFile)) ?? [];
        }
        // A file that cannot be read holds no sign-in that could be used.
        catch (JsonException)
        {
            return [];
        }
    }

    private void Edit(Action<Dictionary<string, Account>> change)
    {
        lock (WriteLock)
        {
            var accounts = All();
            change(accounts);
            OwnerOnlyFile.Write(paths.AccountsFile, JsonSerializer.Serialize(accounts));
        }
    }

    private sealed class Kept(AccountStore store, Uri address) : ITokenCache
    {
        public ValueTask StoreTokensAsync(TokenContainer tokens, CancellationToken cancellationToken)
        {
            store.Save(address, tokens);
            return ValueTask.CompletedTask;
        }

        public ValueTask<TokenContainer?> GetTokensAsync(CancellationToken cancellationToken) => ValueTask.FromResult(store.Find(address)?.Tokens);
    }
}
