using Enkidu.Contracts;
using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace Enkidu.Core.Team;

/// <summary>Changes the fields of a front matter file one at a time, so that every other line stays as the user wrote it.</summary>
internal static class FrontMatterEdit
{
    /// <summary>The text with some fields set, some taken out and, if given, a new body and name. Only those lines change.</summary>
    /// <param name="set">The fields to write and what each is to hold.</param>
    /// <param name="unset">The fields to take out.</param>
    /// <param name="body">All of the text after the front matter, in place of what is there.</param>
    /// <param name="newName">What the <c>name</c> field is to say.</param>
    /// <exception cref="TeamException">The text has no front matter to change.</exception>
    public static string Rewrite(
        string text, IEnumerable<(string Key, object Value)> set, IReadOnlyList<string>? unset, string? body, string? newName = null)
    {
        if (FrontMatter.Split(text) is null)
        {
            throw Invalid($"The file does not start with a {FrontMatter.Fence} block. Mend it by hand first.");
        }

        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.ReplaceLineEndings("\n").Split('\n').ToList();
        if (newName is not null)
        {
            Set(lines, "name", Written("name", newName));
        }

        foreach (var (key, value) in set)
        {
            Set(lines, key, Written(key, value));
        }

        foreach (var key in unset ?? [])
        {
            Set(lines, key, []);
        }

        if (body is not null)
        {
            var trimmed = body.ReplaceLineEndings("\n").Trim();
            lines.RemoveRange(End(lines) + 1, lines.Count - End(lines) - 1);
            lines.AddRange(trimmed.Length == 0 ? [""] : ["", .. trimmed.Split('\n'), ""]);
        }

        return string.Join(newline, lines);
    }

    /// <summary>The fields of the front matter as written; null when it cannot be read.</summary>
    public static Dictionary<string, object?>? Front(string text)
    {
        try
        {
            return FrontMatter.Split(text) is { } parts
                ? new DeserializerBuilder().WithDuplicateKeyChecking().Build().Deserialize<Dictionary<string, object?>?>(parts.Front)
                : null;
        }
        catch (YamlException)
        {
            return null;
        }
    }

    /// <summary>Why the text cannot be changed safely; null when it can. A field written in a way <see cref="Set"/> does not recognise would end up in the file twice.</summary>
    public static string? Readable(string text) =>
        Front(text) is null ? "The file is written in a way that cannot be changed safely. Change it by hand." : null;

    private static int End(List<string> lines) => lines.FindIndex(1, line => line.TrimEnd() == FrontMatter.Fence);

    // A field is its line and the indented or listed lines that carry on from it.
    private static void Set(List<string> lines, string key, string[] replacement)
    {
        var end = End(lines);
        var start = lines.FindIndex(1, end - 1, line => line.StartsWith(key, StringComparison.Ordinal) && line[key.Length..].TrimStart().StartsWith(':'));
        if (start < 0)
        {
            lines.InsertRange(end, replacement);
            return;
        }

        var after = start + 1;
        for (var index = after; index < end; index++)
        {
            var line = lines[index];
            if (line.StartsWith(' ') || line.StartsWith('\t') || line == "-" || line.StartsWith("- ", StringComparison.Ordinal))
            {
                after = index + 1;
            }
            else if (line.Trim().Length > 0)
            {
                break;
            }
        }

        lines.RemoveRange(start, after - start);
        lines.InsertRange(start, replacement);
    }

    // Quoted whenever YAML would otherwise read the text as something else.
    private static string[] Written(string key, object value) =>
        new SerializerBuilder().WithQuotingNecessaryStrings().Build()
            .Serialize(new Dictionary<string, object> { [key] = value }).ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');

    private static TeamException Invalid(string message) => new(ErrorCodes.InvalidRequest, message);
}
