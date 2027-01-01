using Dapper;
using Enkidu.Core.Storage;

namespace Enkidu.Core.CustomTools;

/// <summary>The custom tools the user said may run, each as the folder was when they said it.</summary>
public sealed class TrustedTools(Database database, TimeProvider time)
{
    /// <summary>Follows the fingerprint in what is stored when the user said yes to a tool that runs confined.</summary>
    public const string ConfinedMark = "+confined";

    /// <summary>
    /// Says whether what is stored covers a run of the folder with this fingerprint. A tool trusted after a question that
    /// said it runs confined is trusted for confined runs only; one trusted as running with the user's rights also covers a
    /// confined run, which can do less.
    /// </summary>
    public static bool Covers(string? stored, string hash, bool confined) =>
        stored == hash || (confined && stored == hash + ConfinedMark);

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

    /// <summary>Forgets that the tool was trusted, so that its next use asks.</summary>
    public void Forget(string? space, string name)
    {
        using var connection = database.Open();
        connection.Execute("DELETE FROM trusted_tools WHERE space = @Space AND name = @Name", new { Space = space ?? "", Name = name });
    }
}
