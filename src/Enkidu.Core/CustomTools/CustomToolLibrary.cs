using System.Globalization;
using System.Text.Json;
using Enkidu.Core.Models;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Enkidu.Core.CustomTools;

/// <summary>A tool the user wrote: a folder with a script and a <c>TOOL.md</c> that says how to call it.</summary>
/// <param name="Name">The tool's folder name, which is also what the model calls it.</param>
/// <param name="Parameters">What the model is told the arguments are, as a JSON schema.</param>
/// <param name="Command">The program and its arguments. The arguments the model gives are sent to its standard input.</param>
/// <param name="Secrets">The names of the secrets it is given, and no others.</param>
/// <param name="Folder">The tool's own folder, as a full path.</param>
/// <param name="Space">The name of the space the tool belongs to; null for one that works everywhere.</param>
/// <param name="Source">The text of <c>TOOL.md</c> it was read from, so that a later change to the file can be noticed.</param>
/// <param name="Network">Whether, confined, it may reach the network.</param>
public sealed record CustomToolDefinition(
    string Name,
    string Description,
    JsonElement Parameters,
    IReadOnlyList<string> Command,
    IReadOnlyList<string> Secrets,
    int TimeoutSeconds,
    string Folder,
    string? Space = null,
    string Source = "",
    bool Network = false);

/// <param name="Folder">The folder's name, with its space in front when it is a space's.</param>
/// <param name="Reason">What is wrong with it.</param>
public sealed record ToolProblem(string Folder, string Reason);

/// <param name="Tools">The usable tools, by name.</param>
/// <param name="Problems">The folders left out.</param>
public sealed record CustomToolScan(IReadOnlyList<CustomToolDefinition> Tools, IReadOnlyList<ToolProblem> Problems);

/// <summary>
/// The custom tools in the home folder and its spaces: <c>tools/&lt;name&gt;/TOOL.md</c>, a front matter block holding
/// <c>name</c>, <c>description</c>, <c>command</c>, and optionally <c>parameters</c>, <c>secrets</c>, <c>timeout_seconds</c> and <c>network</c>,
/// and then notes for people, which the model is not shown.
/// </summary>
public static class CustomToolLibrary
{
    public const string FileName = "TOOL.md";

    internal const int DefaultSeconds = 60;

    internal const int LongestSeconds = 600;

    private const int LongestDescription = 1024;

    private const int LongestParameters = 20_000;

    /// <summary>
    /// Reads the tools afresh, so that an edit applies to the next message: those that work everywhere and, inside a space,
    /// that space's, which take the place of one with the same name. A folder without a <c>TOOL.md</c> is left alone.
    /// </summary>
    /// <param name="space">The space's name; null outside every space.</param>
    /// <param name="reserved">The names of the tools Enkidu has itself, which a custom tool cannot take.</param>
    public static CustomToolScan Scan(EnkiduPaths paths, string? space, IReadOnlyCollection<string> reserved)
    {
        var tools = new Dictionary<string, CustomToolDefinition>(StringComparer.Ordinal);
        var problems = new List<ToolProblem>();
        ReadFolder(paths, space: null, reserved, tools, problems);
        if (space is not null)
        {
            ReadFolder(paths, space, reserved, tools, problems);
        }

        return new CustomToolScan([.. tools.Values.OrderBy(tool => tool.Name, StringComparer.Ordinal)], problems);
    }

    /// <summary>Every tool there is, those of each space as well, for listing them. A space's tool is not told from a global one of its name.</summary>
    public static CustomToolScan ScanAll(EnkiduPaths paths, IReadOnlyCollection<string> reserved)
    {
        var tools = new List<CustomToolDefinition>();
        var problems = new List<ToolProblem>();
        foreach (var space in Spaces(paths).Prepend(null))
        {
            var found = new Dictionary<string, CustomToolDefinition>(StringComparer.Ordinal);
            ReadFolder(paths, space, reserved, found, problems);
            tools.AddRange(found.Values);
        }

        return new CustomToolScan(tools, problems);
    }

    /// <summary>The names of the folders that hold a <c>TOOL.md</c>, wherever they are, whether or not the file is right.</summary>
    public static IReadOnlyList<string> Names(EnkiduPaths paths) =>
    [
        .. Spaces(paths).Prepend(null)
            .SelectMany(space => Folders(paths.ToolsDirectoryOf(space)))
            .Select(Path.GetFileName)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal),
    ];

    private static IEnumerable<string> Spaces(EnkiduPaths paths) =>
        Directory.Exists(paths.SpacesDirectory)
            ? Directory.EnumerateDirectories(paths.SpacesDirectory).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal)
            : [];

    private static IEnumerable<string> Folders(string directory) =>
        Directory.Exists(directory)
            ? Directory.EnumerateDirectories(directory).Where(folder => File.Exists(Path.Combine(folder, FileName))).Order(StringComparer.Ordinal)
            : [];

    private static void ReadFolder(
        EnkiduPaths paths,
        string? space,
        IReadOnlyCollection<string> reserved,
        Dictionary<string, CustomToolDefinition> tools,
        List<ToolProblem> problems)
    {
        foreach (var folder in Folders(paths.ToolsDirectoryOf(space)))
        {
            var name = Path.GetFileName(folder);
            var (tool, reason) = Read(folder, reserved);
            if (tool is null)
            {
                problems.Add(new ToolProblem(space is null ? name : $"{space}:{name}", reason!));
            }
            else
            {
                tools[name] = tool with { Space = space };
            }
        }
    }

    /// <summary>The tool a folder with a <c>TOOL.md</c> holds, named as the folder is, or what is wrong with it.</summary>
    public static (CustomToolDefinition? Tool, string? Problem) Read(string folder, IReadOnlyCollection<string> reserved)
    {
        try
        {
            var text = SharedFile.ReadAllText(Path.Combine(folder, FileName));
            var (tool, reason) = Load(Path.GetFileName(folder), folder, text, reserved);
            return (tool is null ? null : tool with { Source = text }, reason);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (null, $"{FileName} could not be read: {exception.Message}");
        }
    }

    /// <summary>What would be wrong with a <c>TOOL.md</c> of this text in the folder; null when it would be a tool.</summary>
    internal static string? Check(string name, string folder, string text, IReadOnlyCollection<string> reserved) =>
        Load(name, folder, text, reserved).Problem;

    // The tool, or what is wrong with the file.
    private static (CustomToolDefinition? Tool, string? Problem) Load(
        string name, string folder, string text, IReadOnlyCollection<string> reserved)
    {
        if (FrontMatter.Split(text) is not { } parts)
        {
            return (null, $"{FileName} must start with a {FrontMatter.Fence} block holding name, description and command.");
        }

        YamlMappingNode front;
        try
        {
            var yaml = new YamlStream();
            yaml.Load(new StringReader(parts.Front));
            if (yaml.Documents.Count == 0 || yaml.Documents[0].RootNode is not YamlMappingNode root)
            {
                return (null, "The front matter must be a list of fields, such as name: and description:.");
            }

            front = root;
        }
        catch (Exception exception) when (exception is YamlException or ArgumentException)
        {
            return (null, $"The front matter is not valid YAML: {(exception.InnerException ?? exception).Message}");
        }

        if (Scalar(front, "name") is not { Length: > 0 } written)
        {
            return (null, "The front matter has no name.");
        }

        if (written != name)
        {
            return (null, $"The name \"{written}\" must be the same as the folder's, \"{name}\".");
        }

        if (!FrontMatter.IsName(name))
        {
            return (null, $"A tool's name has lowercase letters, digits and single hyphens only, and is at most {FrontMatter.LongestName} characters.");
        }

        if (reserved.Contains(name))
        {
            return (null, $"{name} is the name of a tool Enkidu has itself. Choose another.");
        }

        if (Scalar(front, "description") is not { Length: > 0 } description)
        {
            return (null, "The front matter has no description.");
        }

        description = FrontMatter.OneLine(description);
        if (description.Length > LongestDescription)
        {
            return (null, $"The description is longer than {LongestDescription} characters.");
        }

        return Command(front) is not { } command
            ? (null, "command must be a list: the program, then its arguments, such as [python, lookup.py]. It runs in the tool's folder.")
            : CommandProblem(command, folder) is { } bad
                ? (null, bad)
                : Rest(name, description, command, folder, front);
    }

    private static (CustomToolDefinition? Tool, string? Problem) Rest(
        string name, string description, IReadOnlyList<string> command, string folder, YamlMappingNode front)
    {
        var parameters = Parameters(front);
        if (parameters.Problem is not null)
        {
            return (null, parameters.Problem);
        }

        var secrets = TextList(front, "secrets");
        if (secrets is null)
        {
            return (null, "secrets must be a list of names from secrets.env.");
        }

        if (secrets.FirstOrDefault(secret => !IsSecretName(secret)) is { } wrong)
        {
            return (null, $"{wrong} cannot be given to a tool: it is not a name for a secret, or it is one of Enkidu's own.");
        }

        var seconds = DefaultSeconds;
        if (Scalar(front, "timeout_seconds") is { } written
            && !(int.TryParse(written, NumberStyles.None, CultureInfo.InvariantCulture, out seconds) && seconds is >= 1 and <= LongestSeconds))
        {
            return (null, $"timeout_seconds must be a whole number from 1 to {LongestSeconds}.");
        }

        var network = Scalar(front, "network")?.ToLowerInvariant();
        if (network is not (null or "true" or "false"))
        {
            return (null, "network must be true or false.");
        }

        return (new CustomToolDefinition(name, description, parameters.Schema, command, secrets, seconds, folder, Network: network == "true"), null);
    }

    // The keys of Enkidu itself are not for a script to be given, whatever a file says.
    internal static bool IsSecretName(string name) =>
        name.Length > 0
        && (char.IsAsciiLetter(name[0]) || name[0] == '_')
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
        && name != Secrets.ApiTokenName
        && name != Secrets.PushKeyName
        && name != Secrets.TelegramTokenName
        && name != Secrets.TelegramNotifyTokenName
        && !ProviderTable.IsKeyName(name);

    private static string? Scalar(YamlMappingNode map, string key) =>
        map.Children.TryGetValue(key, out var node) && node is YamlScalarNode scalar ? scalar.Value?.Trim() : null;

    // A list of text; empty when the field is not there, null when it is something else.
    private static List<string>? TextList(YamlMappingNode map, string key)
    {
        if (!map.Children.TryGetValue(key, out var node))
        {
            return [];
        }

        return node is YamlSequenceNode sequence && sequence.Children.All(child => child is YamlScalarNode { Value.Length: > 0 })
            ? [.. sequence.Children.Cast<YamlScalarNode>().Select(child => child.Value!)]
            : null;
    }

    private static List<string>? Command(YamlMappingNode map) =>
        TextList(map, "command") is { Count: > 0 } command && !command.Any(part => part.Contains('\0')) ? command : null;

    // The program must be one that can be started directly, and a path in the folder must stay in it.
    private static string? CommandProblem(List<string> command, string folder)
    {
        var program = command[0];
        if (OperatingSystem.IsWindows() && (program.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
            || program.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)))
        {
            return "A .cmd or .bat file cannot be run directly. Run it through the program that reads it, such as [pwsh, -File, run.ps1].";
        }

        if (program.Contains('/') || program.Contains('\\'))
        {
            var full = Path.GetFullPath(program, folder);
            if (!Path.IsPathFullyQualified(program) && Path.GetRelativePath(folder, full).StartsWith("..", StringComparison.Ordinal))
            {
                return $"The program {program} is outside the tool's folder.";
            }
        }

        return null;
    }

    private static (JsonElement Schema, string? Problem) Parameters(YamlMappingNode map)
    {
        if (!map.Children.TryGetValue("parameters", out var node))
        {
            return (JsonElement.Parse("""{"type":"object","properties":{}}"""), null);
        }

        if (node is not YamlMappingNode)
        {
            return (default, "parameters must be a JSON schema of an object, such as type: object with properties: under it.");
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            Write(writer, node);
        }

        var schema = JsonElement.Parse(stream.ToArray());
        if (!schema.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String || type.GetString() != "object")
        {
            return (default, "parameters must describe an object: it needs type: object.");
        }

        return stream.Length > LongestParameters
            ? (default, $"parameters is longer than {LongestParameters} characters.")
            : (schema, null);
    }

    // Plain values keep what they look like: 5 is a number, true a boolean, and "5" in quotes text.
    private static void Write(Utf8JsonWriter writer, YamlNode node)
    {
        switch (node)
        {
            case YamlMappingNode mapping:
                writer.WriteStartObject();
                foreach (var (key, value) in mapping.Children)
                {
                    writer.WritePropertyName((key as YamlScalarNode)?.Value ?? "");
                    Write(writer, value);
                }

                writer.WriteEndObject();
                break;
            case YamlSequenceNode sequence:
                writer.WriteStartArray();
                foreach (var child in sequence.Children)
                {
                    Write(writer, child);
                }

                writer.WriteEndArray();
                break;
            case YamlScalarNode { Style: ScalarStyle.Plain } scalar:
                WritePlain(writer, scalar.Value);
                break;
            case YamlScalarNode scalar:
                writer.WriteStringValue(scalar.Value);
                break;
        }
    }

    private static void WritePlain(Utf8JsonWriter writer, string? value)
    {
        if (value is null or "" or "~" or "null")
        {
            writer.WriteNullValue();
        }
        else if (bool.TryParse(value, out var flag))
        {
            writer.WriteBooleanValue(flag);
        }
        else if (long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole))
        {
            writer.WriteNumberValue(whole);
        }
        else if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var fraction) && double.IsFinite(fraction))
        {
            writer.WriteNumberValue(fraction);
        }
        else
        {
            writer.WriteStringValue(value);
        }
    }
}
