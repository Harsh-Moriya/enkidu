using System.Collections.Concurrent;
using Dapper;
using Enkidu.Core.Storage;

namespace Enkidu.Core.CustomTools;

/// <summary>The custom tools the user said may run, each as the folder was when they said it.</summary>
public sealed class TrustedTools(Database database, TimeProvider time)
{
    // The fingerprint the user was last asked about for each tool, so that only what they were shown can be trusted.
    private readonly ConcurrentDictionary<(string Space, string Name), string> _asked = new();

    /// <summary>The fingerprint of the folder the user trusted; null when they have not trusted the tool.</summary>
    /// <param name="space">The name of the space the tool belongs to; null for one that works everywhere.</param>
    public string? Find(string? space, string name)
    {
        using var connection = database.Open();
        return connection.QuerySingleOrDefault<string>(
            "SELECT hash FROM trusted_tools WHERE space = @Space AND name = @Name", new { Space = space ?? "", Name = name });
    }

    /// <summary>Notes that the user is being asked whether to trust the tool as the folder is now.</summary>
    public void Ask(string? space, string name, string hash) => _asked[(space ?? "", name)] = hash;

    /// <summary>Notes that nobody is being asked about the tool, as it is trusted as it is.</summary>
    public void Withdraw(string? space, string name) => _asked.TryRemove((space ?? "", name), out _);

    /// <summary>
    /// Trusts the tool as the folder is now, if that is what the user was asked about and has said yes to.
    /// False when the folder is not as it was when they were asked.
    /// </summary>
    public bool Accept(string? space, string name, string hash)
    {
        if (!_asked.TryGetValue((space ?? "", name), out var asked) || asked != hash)
        {
            return false;
        }

        Trust(space, name, hash);
        _asked.TryRemove((space ?? "", name), out _);
        return true;
    }

    /// <summary>Trusts the tool as the folder is now, in place of any version trusted before.</summary>
    public void Trust(string? space, string name, string hash)
    {
        using var connection = database.Open();
        connection.Execute(
            """
            INSERT INTO trusted_tools (space, name, hash, trusted_at) VALUES (@Space, @Name, @Hash, @Now)
            ON CONFLICT (space, name) DO UPDATE SET hash = excluded.hash, trusted_at = excluded.trusted_at
            """,
            new { Space = space ?? "", Name = name, Hash = hash, Now = time.GetUtcNow() });
    }
}
