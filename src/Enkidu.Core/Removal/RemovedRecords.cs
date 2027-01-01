using Dapper;
using Microsoft.Data.Sqlite;

namespace Enkidu.Core.Removal;

/// <summary>The rows that say where a file, task or tool that was moved aside came from.</summary>
public static class RemovedRecords
{
    /// <param name="path">Where it is now, relative to the home folder, with forward slashes.</param>
    /// <param name="kind">File, task or tool.</param>
    /// <param name="origin">Where it was.</param>
    public static void Add(SqliteConnection connection, string path, string kind, string origin, DateTimeOffset now) =>
        connection.Execute(
            """
            INSERT INTO removed_items (path, kind, origin, removed_at) VALUES (@path, @kind, @origin, @now)
            ON CONFLICT (path) DO UPDATE SET kind = excluded.kind, origin = excluded.origin, removed_at = excluded.removed_at
            """,
            new { path, kind, origin, now });
}
