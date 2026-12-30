using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Enkidu.Contracts;

namespace Enkidu.Core.Mcp;

/// <summary>Changing one server of an <c>mcp.yaml</c>, leaving every line that is not its own as it was written.</summary>
public static partial class McpConfig
{
    private static readonly Lock Writing = new();

    /// <summary>The entry of a server as its file writes it; null when the file has none of the name.</summary>
    /// <exception cref="InvalidDataException">The file cannot be read.</exception>
    public static McpServerEntry? Entry(EnkiduPaths paths, string? space, string name) =>
        !Entries(paths.McpFileOf(space)).TryGetValue(name, out var entry)
            ? null
            : new McpServerEntry(
                entry?.Description, entry?.Command, entry?.Args, entry?.Env, entry?.Url, entry?.Headers, entry?.TimeoutSeconds,
                entry?.Folders, entry?.Network, entry?.SignIn);

    /// <summary>What is wrong with an entry under the name; null when it can be used.</summary>
    public static string? Problem(EnkiduPaths paths, string? space, string name, McpServerEntry entry) =>
        Load(paths, name, Read(entry), space).Problem;

    /// <summary>The names of the secrets the entry's variables and headers name.</summary>
    public static IReadOnlyList<string> SecretNames(McpServerEntry entry) =>
    [
        .. (entry.Env?.Values ?? []).Concat(entry.Headers?.Values ?? [])
            .SelectMany(value => Reference().Matches(value ?? "").Select(match => match.Groups[1].Value))
            .Distinct(StringComparer.Ordinal),
    ];

    /// <summary>Writes the server's entry in place of the one of its name, or adds it. The caller has checked it with <see cref="Problem"/>.</summary>
    /// <returns>False when <paramref name="create"/> is set and there is one of the name already, and nothing is written.</returns>
    /// <exception cref="InvalidDataException">The file cannot be changed safely; it is left as it was.</exception>
    public static bool Save(EnkiduPaths paths, string? space, string name, McpServerEntry entry, bool create)
    {
        lock (Writing)
        {
            var file = paths.McpFileOf(space);
            if (create && Entries(file).ContainsKey(name))
            {
                return false;
            }

            Change(file, name, Read(entry));
            return true;
        }
    }

    /// <summary>Takes the server's entry out; false when the file has none of the name.</summary>
    /// <exception cref="InvalidDataException">The file cannot be changed safely; it is left as it was.</exception>
    public static bool Remove(EnkiduPaths paths, string? space, string name)
    {
        lock (Writing)
        {
            var file = paths.McpFileOf(space);
            if (!Entries(file).ContainsKey(name))
            {
                return false;
            }

            Change(file, name, null);
            return true;
        }
    }

    private static McpEntry Read(McpServerEntry entry) => new()
    {
        Description = entry.Description,
        Command = entry.Command,
        Args = entry.Args?.ToList(),
        Env = entry.Env?.ToDictionary(),
        Url = entry.Url,
        Headers = entry.Headers?.ToDictionary(),
        TimeoutSeconds = entry.TimeoutSeconds,
        Folders = entry.Folders?.ToList(),
        Network = entry.Network,
        SignIn = entry.SignIn,
    };

    private static Dictionary<string, McpEntry?> Entries(string file) => YamlFile.Read<McpDocument>(file)?.Servers ?? [];

    // The file is read back afterwards: if it does not then hold what was meant, it is put back as it was.
    private static void Change(string file, string name, McpEntry? entry)
    {
        var expected = Entries(file);
        if (entry is null)
        {
            expected.Remove(name);
        }
        else
        {
            expected[name] = entry;
        }

        var before = File.Exists(file) ? SharedFile.ReadAllText(file) : null;
        var newline = before?.Contains("\r\n", StringComparison.Ordinal) == true ? "\r\n" : "\n";
        OwnerOnlyFile.Write(file, Put(before ?? "", name, entry, newline));
        if (Says(file, expected))
        {
            return;
        }

        if (before is null)
        {
            File.Delete(file);
        }
        else
        {
            OwnerOnlyFile.Write(file, before);
        }

        throw new InvalidDataException($"The app cannot change a file written as {file} is. Edit it on the server.");
    }

    private static bool Says(string file, Dictionary<string, McpEntry?> expected)
    {
        try
        {
            var read = Entries(file);
            return read.Count == expected.Count && read.All(pair =>
                expected.TryGetValue(pair.Key, out var meant) && Block(pair.Key, pair.Value, "  ", "\n") == Block(pair.Key, meant, "  ", "\n"));
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    // The text with the server's lines replaced, added or, for no entry, taken out.
    private static string Put(string text, string name, McpEntry? entry, string newline)
    {
        // The line that opens the servers and every indented line under it, with the blank lines and comments between them.
        var section = Regex.Match(text, @"^servers[ \t]*:[^\n]*(\n|$)((\r?\n|#[^\n]*\n)*[ \t]+\S[^\n]*(\n|$))*", RegexOptions.Multiline);
        if (!section.Success)
        {
            return entry is null ? text : EnkiduConfig.Appended(text, $"servers:{newline}{Block(name, entry, "  ", newline)}", newline);
        }

        // An empty map written on the line is opened up for lines under it.
        var lines = Regex.Replace(section.Value, @"^servers[ \t]*:[ \t]*(\{[ \t]*\}|null|~)", "servers:");
        var indent = Regex.Match(lines, @"^([ \t]+)[^ \t\r\n#]", RegexOptions.Multiline) is { Success: true } first ? first.Groups[1].Value : "  ";
        // The line with the server's name and every line indented further than it.
        var found = Regex.Match(
            lines,
            $@"^{indent}(['""]?){Regex.Escape(name)}\1[ \t]*:[^\n]*(\n|$)((\r?\n|[ \t]*#[^\n]*\n)*{indent}[ \t]+\S[^\n]*(\n|$))*",
            RegexOptions.Multiline);
        if (found.Success)
        {
            var put = entry is null ? "" : Block(name, entry, indent, newline);
            lines = lines[..found.Index] + put + lines[(found.Index + found.Length)..];
        }
        else if (entry is not null)
        {
            lines = EnkiduConfig.Appended(lines, Block(name, entry, indent, newline), newline);
        }

        return text[..section.Index] + lines + text[(section.Index + section.Length)..];
    }

    // Text is written quoted, and lists and maps as they are written in JSON, which YAML reads the same way.
    private static string Block(string name, McpEntry? entry, string indent, string newline)
    {
        var text = new StringBuilder($"{indent}{name}:{newline}");
        if (entry is null)
        {
            return text.ToString();
        }

        void Line(string key, string? value)
        {
            if (value is not null)
            {
                text.Append($"{indent}{indent}{key}: {value}{newline}");
            }
        }

        static string? Quoted(string? value) =>
            value is null ? null : $"\"{JsonEncodedText.Encode(value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping)}\"";

        static string? List(List<string>? values) =>
            values is not { Count: > 0 } ? null : $"[{string.Join(", ", values.Select(Quoted))}]";

        static string? Map(Dictionary<string, string>? values) =>
            values is not { Count: > 0 } ? null : $"{{{string.Join(", ", values.Select(pair => $"{Quoted(pair.Key)}: {Quoted(pair.Value)}"))}}}";

        static string? Flag(bool? value) => value is null ? null : value.Value ? "true" : "false";

        Line("description", string.IsNullOrEmpty(entry.Description) ? null : Quoted(entry.Description));
        Line("command", Quoted(entry.Command));
        Line("args", List(entry.Args));
        Line("env", Map(entry.Env));
        Line("url", Quoted(entry.Url));
        Line("headers", Map(entry.Headers));
        Line("timeout_seconds", entry.TimeoutSeconds?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Line("folders", List(entry.Folders));
        Line("network", Flag(entry.Network));
        Line("sign_in", Flag(entry.SignIn));
        return text.ToString();
    }
}
