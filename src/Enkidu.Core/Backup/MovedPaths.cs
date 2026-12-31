using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.Sqlite;

namespace Enkidu.Core.Backup;

/// <summary>
/// Names the folders of the computer a backup was made on as this one's are named: Enkidu's home folder, and the folder of
/// the user it ran as. Settings that name a folder are rewritten, and what was written to be read, such as a chat's words
/// or a note, stays as it was.
/// </summary>
internal sealed class MovedPaths
{
    private readonly (string From, string To)[] _moves;
    private readonly Regex _found;
    private readonly StringComparison _comparison;

    private MovedPaths((string From, string To)[] moves)
    {
        // The longest first: Enkidu's folder is usually inside the user's, and each place in a text is rewritten once.
        _moves = [.. moves.OrderByDescending(move => move.From.Length)];
        var windows = !_moves[0].From.StartsWith('/');
        _comparison = windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        // Whole names only, so that neither /mnt/home/me nor /home/me-too is taken for /home/me.
        _found = new Regex(
            $@"(?<![^\s""'\[\{{,=:])({string.Join('|', _moves.Select(move => Regex.Escape(move.From)))})(?=$|[/\\""'\s,\]\}}])",
            RegexOptions.Multiline | (windows ? RegexOptions.IgnoreCase : RegexOptions.None));
    }

    /// <returns>Null when nothing is to be renamed: the backup does not say, or the folders are named alike.</returns>
    public static MovedPaths? Between(BackupManifest manifest, string home, string userHome)
    {
        var moves = new List<(string From, string To)>();
        foreach (var (from, to) in new[] { (manifest.Home, home), (manifest.UserHome, userHome) })
        {
            // A path of Windows has no counterpart on Linux, nor the other way. A root alone would name every path.
            if (from is null || from.TrimEnd('/', '\\') is not { Length: > 2 } old || old.StartsWith('/') != to.StartsWith('/'))
            {
                continue;
            }

            moves.Add((old, to.TrimEnd('/', '\\')));
            // As a quoted YAML or JSON string writes a path of Windows.
            if (old.Contains('\\'))
            {
                moves.Add((old.Replace("\\", @"\\"), to.TrimEnd('/', '\\').Replace("\\", @"\\")));
            }
        }

        // A folder named as before stays in the list, so that what is in it is not taken for the folder around it.
        return moves.All(move => move.From == move.To) ? null : new MovedPaths([.. moves]);
    }

    /// <summary>Rewrites the settings of a home folder that has been extracted and is not in use yet.</summary>
    public void Apply(string folder)
    {
        var database = Path.Combine(folder, "state", "enkidu.db");
        if (File.Exists(database))
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
            connection.Open();
            using var transaction = connection.BeginTransaction();
            var folders = connection.Query<string>(
                "SELECT DISTINCT working_dir FROM conversations WHERE working_dir IS NOT NULL", transaction: transaction).ToList();
            foreach (var old in folders)
            {
                if (Text(old) is var moved && moved != old)
                {
                    connection.Execute("UPDATE conversations SET working_dir = @moved WHERE working_dir = @old", new { moved, old }, transaction);
                }
            }

            transaction.Commit();
        }

        var spaces = Path.Combine(folder, "spaces");
        string[] places = [folder, .. Directory.Exists(spaces) ? Directory.GetDirectories(spaces) : []];
        foreach (var place in places)
        {
            Rewrite(Path.Combine(place, "mcp.yaml"), Text);
            // The setting in the lines between the two dashes, and not what the space tells a model below them.
            Rewrite(Path.Combine(place, "SPACE.md"), text => Regex.Replace(
                text, @"\A---\r?\n[\s\S]*?^---", front => Settings(front.Value, "^working_folder"), RegexOptions.Multiline));
        }

        Rewrite(Path.Combine(folder, "config.yaml"), text => Settings(text, @"^[ \t]+working_folder"));
    }

    // The lines that set the folder, and no other.
    private string Settings(string text, string key) =>
        Regex.Replace(text, $@"{key}[ \t]*:.*$", line => Text(line.Value), RegexOptions.Multiline);

    private string Text(string text) =>
        _found.Replace(text, found => _moves.First(move => move.From.Equals(found.Value, _comparison)).To);

    private static void Rewrite(string file, Func<string, string> change)
    {
        if (!File.Exists(file))
        {
            return;
        }

        var before = File.ReadAllText(file);
        if (change(before) is var after && after != before)
        {
            File.WriteAllText(file, after);
        }
    }
}
