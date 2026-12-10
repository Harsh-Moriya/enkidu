using Dapper;
using Enkidu.Core.Storage;

namespace Enkidu.Core.CustomTools;

/// <summary>The custom tools the user said may run, each as the folder was when they said it.</summary>
public sealed class TrustedTools(Database database, TimeProvider time)
{
    /// <summary>The fingerprint of the folder the user trusted; null when they have not trusted the tool.</summary>
    /// <param name="space">The name of the space the tool belongs to; null for one that works everywhere.</param>
    public string? Find(string? space, string name)
    {
        using var connection = database.Open();
        return connection.QuerySingleOrDefault<string>(
            "SELECT hash FROM trusted_tools WHERE space = @Space AND name = @Name", new { Space = space ?? "", Name = name });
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
