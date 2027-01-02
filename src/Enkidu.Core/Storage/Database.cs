using Dapper;
using Microsoft.Data.Sqlite;

namespace Enkidu.Core.Storage;

/// <summary>The SQLite database that records activity.</summary>
public sealed class Database(string file) : IDisposable
{
    private readonly string _connectionString =
        new SqliteConnectionStringBuilder { DataSource = file, ForeignKeys = true }.ToString();

    static Database() => SqliteTypeHandlers.Register();

    /// <summary>Opens a connection. The provider retries while another writer holds the lock.</summary>
    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    /// <summary>Closes the pooled connections, which otherwise keep the file open.</summary>
    public void Dispose()
    {
        using var connection = new SqliteConnection(_connectionString);
        SqliteConnection.ClearPool(connection);
    }

    /// <summary>The newest schema version this enkidu knows.</summary>
    public static int SchemaVersion => ReadMigrations().Length;

    /// <summary>What a database file says of itself, read without changing what it holds.</summary>
    /// <returns>Its schema version, and why it cannot be read or what is wrong in it; null when nothing is.</returns>
    public static (int Version, string? Damage) Inspect(string file)
    {
        try
        {
            using var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            connection.Open();
            var version = connection.ExecuteScalar<int>("PRAGMA user_version");
            var said = connection.Query<string>("PRAGMA quick_check(1)").First();
            return (version, said == "ok" ? null : said.ReplaceLineEndings(" "));
        }
        catch (SqliteException exception)
        {
            return (0, exception.Message);
        }
    }

    /// <summary>Brings the schema up to date, applying all pending migrations or none.</summary>
    /// <exception cref="InvalidDataException">A newer version of Enkidu wrote the database.</exception>
    public void Migrate()
    {
        var migrations = ReadMigrations();
        using var connection = Open();
        connection.Execute("PRAGMA journal_mode = WAL");

        // The transaction takes the write lock at once, so the version cannot change before the scripts run.
        using var transaction = connection.BeginTransaction();
        var version = connection.ExecuteScalar<int>("PRAGMA user_version", transaction: transaction);
        if (version > migrations.Length)
        {
            throw new InvalidDataException(
                $"{file} has schema version {version}, but this enkidu supports up to {migrations.Length}. Update enkidu.");
        }

        foreach (var migration in migrations.Skip(version))
        {
            connection.Execute(migration, transaction: transaction);
        }

        // PRAGMA takes no parameters; the value is the number of embedded scripts.
        connection.Execute($"PRAGMA user_version = {migrations.Length}", transaction: transaction);
        transaction.Commit();
    }

    /// <summary>The embedded scripts in version order, which their numbered names give.</summary>
    private static string[] ReadMigrations()
    {
        var assembly = typeof(Database).Assembly;
        return assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith("Migrations/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(name =>
            {
                using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
                return reader.ReadToEnd();
            })
            .ToArray();
    }
}
