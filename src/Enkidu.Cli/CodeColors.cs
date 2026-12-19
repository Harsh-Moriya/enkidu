using System.Text;
using Enkidu.Cli.Live;

namespace Enkidu.Cli;

/// <summary>
/// Colors for a line of code in a reply. This is not a parser: it picks out comments, strings, numbers and the common
/// keywords of a few language families, which is enough to read by, and leaves any other language as it is.
/// </summary>
internal static class CodeColors
{
    private static readonly HashSet<string> Slashes = new(StringComparer.OrdinalIgnoreCase)
    {
        "cs", "csharp", "c", "cpp", "c++", "java", "js", "javascript", "jsx", "ts", "typescript", "tsx", "go", "rust", "rs",
        "kotlin", "swift", "php", "dart", "scala",
    };

    private static readonly HashSet<string> Hashes = new(StringComparer.OrdinalIgnoreCase)
    {
        "py", "python", "sh", "bash", "shell", "zsh", "yaml", "yml", "ruby", "rb", "toml", "powershell", "ps1", "dockerfile",
    };

    private static readonly HashSet<string> Sql = new(StringComparer.OrdinalIgnoreCase) { "sql" };

    private static readonly HashSet<string> Json = new(StringComparer.OrdinalIgnoreCase) { "json", "jsonc" };

    private static readonly HashSet<string> Words = new(StringComparer.Ordinal)
    {
        "abstract", "as", "async", "await", "base", "bool", "break", "case", "catch", "class", "const", "continue", "default",
        "def", "defer", "delete", "do", "elif", "else", "enum", "except", "export", "extends", "false", "fi", "final", "finally",
        "fn", "for", "foreach", "from", "func", "function", "if", "implements", "import", "in", "interface", "internal", "is",
        "let", "lambda", "match", "namespace", "new", "nil", "None", "not", "null", "or", "and", "override", "package", "pass",
        "private", "protected", "public", "raise", "readonly", "record", "return", "self", "static", "struct", "switch", "then",
        "this", "throw", "true", "True", "False", "try", "type", "typeof", "using", "var", "void", "while", "with", "yield",
    };

    private static readonly HashSet<string> SqlWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "select", "from", "where", "insert", "into", "values", "update", "set", "delete", "create", "table", "alter", "drop",
        "join", "left", "right", "inner", "outer", "on", "group", "by", "order", "having", "limit", "and", "or", "not", "null",
        "as", "distinct", "union", "index", "primary", "key", "foreign", "references", "case", "when", "then", "else", "end",
    };

    /// <summary>The line with colors, or as it was for a language that is not one of the few that are colored.</summary>
    /// <param name="inComment">Whether the line starts inside a comment that began on an earlier line and has not ended.</param>
    public static string Line(Palette palette, string? language, string line, ref bool inComment)
    {
        var name = language?.Split(' ', 2)[0] ?? "";
        var slashes = Slashes.Contains(name);
        var hashes = Hashes.Contains(name);
        var sql = Sql.Contains(name);
        var json = Json.Contains(name);
        if (!palette.Colored || !(slashes || hashes || sql || json))
        {
            return line;
        }

        var comment = palette.Faint with { Italic = true };
        var result = new StringBuilder();
        var at = 0;
        while (at < line.Length)
        {
            if (inComment)
            {
                var end = line.IndexOf("*/", at, StringComparison.Ordinal);
                var stop = end < 0 ? line.Length : end + 2;
                result.Append(palette.Apply(comment, line[at..stop]));
                inComment = end < 0;
                at = stop;
                continue;
            }

            var c = line[at];
            if ((slashes && line.AsSpan(at).StartsWith("//")) || (hashes && c == '#') || (sql && line.AsSpan(at).StartsWith("--")))
            {
                result.Append(palette.Apply(comment, line[at..]));
                break;
            }

            if ((slashes || sql) && line.AsSpan(at).StartsWith("/*"))
            {
                inComment = true;
                result.Append(palette.Apply(comment, "/*"));
                at += 2;
                continue;
            }

            if (c is '"' or '\'' or '`')
            {
                var stop = EndOfString(line, at);
                result.Append(palette.Apply(palette.Notice, line[at..stop]));
                at = stop;
                continue;
            }

            if (char.IsAsciiDigit(c) && (at == 0 || !IsWord(line[at - 1])))
            {
                var stop = at;
                while (stop < line.Length && (char.IsAsciiLetterOrDigit(line[stop]) || line[stop] is '.' or '_'))
                {
                    stop++;
                }

                result.Append(palette.Apply(palette.Code, line[at..stop]));
                at = stop;
                continue;
            }

            if (char.IsAsciiLetter(c) || c == '_')
            {
                var stop = at;
                while (stop < line.Length && IsWord(line[stop]))
                {
                    stop++;
                }

                var word = line[at..stop];
                var keyword = json ? word is "true" or "false" or "null" : sql ? SqlWords.Contains(word) : Words.Contains(word);
                result.Append(keyword ? palette.Apply(palette.Accent, word) : word);
                at = stop;
                continue;
            }

            result.Append(c);
            at++;
        }

        return result.ToString();
    }

    private static bool IsWord(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    // A string runs to its closing quote, or to the end of the line when it has none.
    private static int EndOfString(string line, int start)
    {
        for (var at = start + 1; at < line.Length; at++)
        {
            if (line[at] == '\\')
            {
                at++;
            }
            else if (line[at] == line[start])
            {
                return at + 1;
            }
        }

        return line.Length;
    }
}
