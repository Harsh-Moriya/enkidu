using System.Globalization;
using System.Text.RegularExpressions;
using Enkidu.Core.Diagnosis;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;

namespace Enkidu.Core;

/// <summary>Settings read from <c>config.yaml</c>.</summary>
/// <param name="ServicePort">The port the service listens on.</param>
/// <param name="DefaultModel">Answers conversations that name no model of their own.</param>
/// <param name="CheapModel">For small jobs done on the side.</param>
/// <param name="Reasoning"><c>off</c> or <c>default</c> for every model; null when the file says neither.</param>
/// <param name="ClaudePath">Where the <c>claude</c> executable is, when it is not found on its own.</param>
/// <param name="ClaudeModels">Names of Claude models to offer besides the built-in ones.</param>
/// <param name="Sandbox">How programs run for the model are confined; the defaults when null.</param>
/// <param name="DailyCapUsd">The most all task runs may spend in a local day, in dollars; null for no limit.</param>
/// <param name="ChatFolder">Where a chat works when its client names no folder and it is in no space; null for the chat folder among the files.</param>
/// <param name="TimeZone">The time zone times are read and shown in; null for the computer's.</param>
/// <param name="Web">Where the web app is served; null when it is off.</param>
public sealed partial record EnkiduConfig(
    int ServicePort,
    string DefaultModel,
    string CheapModel,
    string? Reasoning,
    string? ClaudePath = null,
    IReadOnlyList<string>? ClaudeModels = null,
    SandboxSettings? Sandbox = null,
    double? DailyCapUsd = null,
    string? ChatFolder = null,
    string? TimeZone = null,
    WebSettings? Web = null)
{
    public const int DefaultServicePort = 47318;

    public const string BuiltInDefaultModel = "openrouter:deepseek/deepseek-v4.1-flash";

    public const string BuiltInCheapModel = "openrouter:deepseek/deepseek-v4.1-flash";

    public const string BuiltInImageModel = "openrouter:google/gemini-2.5-flash-image";

    /// <summary>Makes pictures when a message chooses no model for it. One of OpenRouter's.</summary>
    public string ImageModel { get; init; } = BuiltInImageModel;

    public const string BuiltInSpeechModel = "openrouter:openai/whisper-large-v3-turbo";

    /// <summary>Writes out what is said into the microphone. One of OpenRouter's.</summary>
    public string SpeechModel { get; init; } = BuiltInSpeechModel;

    /// <summary>Whether the small-job model takes the fillers out of what was said and punctuates it.</summary>
    public bool TidiesSpeech { get; init; } = true;

    /// <exception cref="InvalidDataException">The file is not valid YAML, names an unknown setting or holds a bad value.</exception>
    public static EnkiduConfig Load(EnkiduPaths paths)
    {
        var document = YamlFile.Read<Document>(paths.ConfigFile);
        var port = document?.Service?.Port ?? DefaultServicePort;
        if (port is < 1 or > 65535)
        {
            throw new InvalidDataException($"service.port in {paths.ConfigFile} must be between 1 and 65535, not {port}.");
        }

        var reasoning = document?.Model?.Reasoning;
        if (reasoning is not (null or "off" or "default"))
        {
            throw new InvalidDataException($"model.reasoning in {paths.ConfigFile} must be off or default, not \"{reasoning}\".");
        }

        if (document?.Caps?.DailyUsd is <= 0)
        {
            throw new InvalidDataException($"caps.daily_usd in {paths.ConfigFile} must be more than 0, not {document.Caps.DailyUsd}.");
        }

        var chatFolder = document?.Chats?.WorkingFolder?.Trim();
        if (chatFolder is not null && !Path.IsPathFullyQualified(chatFolder))
        {
            throw new InvalidDataException($"chats.working_folder in {paths.ConfigFile} must be a full path, not \"{chatFolder}\".");
        }

        var timeZone = document?.Timezone?.Trim();
        if (timeZone is not null && !TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out _))
        {
            throw new InvalidDataException($"timezone in {paths.ConfigFile} must name a time zone, such as Europe/London, not \"{timeZone}\".");
        }

        return new EnkiduConfig(
            port,
            ModelId("model.default", document?.Model?.Default ?? BuiltInDefaultModel, paths),
            ModelId("model.cheap", document?.Model?.Cheap ?? BuiltInCheapModel, paths),
            reasoning,
            document?.Claude?.Path,
            ClaudeModelNames(document?.Claude?.Models, paths),
            SandboxOf(document?.Sandbox, paths),
            document?.Caps?.DailyUsd,
            chatFolder,
            timeZone,
            WebOf(document?.Web, port, paths))
        {
            ImageModel = OpenRouterModel("model.images", document?.Model?.Images ?? BuiltInImageModel, BuiltInImageModel, paths),
            SpeechModel = OpenRouterModel("model.speech", document?.Model?.Speech ?? BuiltInSpeechModel, BuiltInSpeechModel, paths),
            TidiesSpeech = document?.Model?.TidySpeech ?? true,
        };
    }

    // One writer at a time, since each reads the file, changes a part of it and writes it all.
    private static readonly Lock Writing = new();

    /// <summary>
    /// Sets or takes out the <c>timezone</c> line of <c>config.yaml</c>, leaving the rest of the file as it was written.
    /// </summary>
    /// <param name="zone">A zone the computer knows; null takes the line out.</param>
    /// <exception cref="InvalidDataException">The file could not be read with the line in it; it is left as it was.</exception>
    public static void SaveTimeZone(EnkiduPaths paths, string? zone) =>
        Save(paths, (text, newline) => Placed(text, TimeZoneLine(), zone is null ? "" : $"timezone: {zone}{newline}", newline));

    /// <summary>
    /// Sets or takes out the <c>web</c> section of <c>config.yaml</c>, leaving the rest of the file as it was written.
    /// </summary>
    /// <param name="web">Where the web app is to be served; null takes the section out.</param>
    /// <exception cref="InvalidDataException">The settings cannot be used; the file is left as it was.</exception>
    public static void SaveWeb(EnkiduPaths paths, WebSettings? web) =>
        Save(paths, (text, newline) => Placed(
            text, WebSection(), web is null ? "" : $"web:{newline}  domain: {web.Domain}{newline}  port: {web.Port}{newline}", newline));

    /// <summary>
    /// Sets or takes out lines of the <c>model</c> section of <c>config.yaml</c>, leaving the rest of the file as it was
    /// written. For each, null leaves the line as it is and an empty one takes it out.
    /// </summary>
    /// <returns>The settings as the file has them afterwards.</returns>
    /// <exception cref="InvalidDataException">The settings cannot be used; the file is left as it was.</exception>
    public static EnkiduConfig SaveModels(EnkiduPaths paths, string? defaultModel, string? cheapModel, string? reasoning, string? imageModel = null, string? speechModel = null, bool? tidiesSpeech = null) =>
        Save(paths, (text, newline) =>
        {
            foreach (var (key, value) in new[] { ("default", defaultModel), ("cheap", cheapModel), ("reasoning", reasoning), ("images", imageModel), ("speech", speechModel),
                // Tidying is what is done unasked, so only its being off is written.
                ("tidy_speech", tidiesSpeech is { } tidies ? tidies ? "" : "false" : null) })
            {
                if (value is not null)
                {
                    text = WithLine(text, "model", key, value, newline);
                }
            }

            return text;
        });

    /// <summary>Sets or takes out the line of the daily limit, leaving the rest of <c>config.yaml</c> as it was written.</summary>
    /// <param name="usd">More than nothing; null takes the limit away.</param>
    /// <exception cref="InvalidDataException">The settings cannot be used; the file is left as it was.</exception>
    public static EnkiduConfig SaveDailyCap(EnkiduPaths paths, double? usd) =>
        Save(paths, (text, newline) => WithLine(text, "caps", "daily_usd", usd?.ToString(CultureInfo.InvariantCulture) ?? "", newline));

    /// <summary>Sets or takes out the line of the chat folder, leaving the rest of <c>config.yaml</c> as it was written.</summary>
    /// <param name="folder">A full path; null takes the line out.</param>
    /// <exception cref="InvalidDataException">The settings cannot be used; the file is left as it was.</exception>
    public static EnkiduConfig SaveChatFolder(EnkiduPaths paths, string? folder) =>
        // Quoted, so that nothing in a path is read as YAML.
        Save(paths, (text, newline) =>
            WithLine(text, "chats", "working_folder", folder is null ? "" : $"'{folder.Replace("'", "''")}'", newline));

    // Sets a line of a section, or takes it out when the value is empty.
    internal static string WithLine(string text, string name, string key, string value, string newline)
    {
        var line = value.Length == 0 ? "" : $"{key}: {value}{newline}";
        // The line that opens the section and every indented line under it, with the blank lines and comments between them.
        var section = Regex.Match(
            text, $@"^{name}[ \t]*:[^\n]*(\n|$)(([ \t]*\r?\n|#[^\n]*\n)*[ \t]+\S[^\n]*(\n|$))*", RegexOptions.Multiline);
        if (!section.Success)
        {
            return line.Length == 0 ? text : Appended(text, $"{name}:{newline}  {line}", newline);
        }

        var lines = section.Value;
        var found = Regex.Match(lines, $@"^([ \t]+){key}[ \t]*:[^\n]*(\n|$)", RegexOptions.Multiline);
        if (found.Success)
        {
            var put = line.Length == 0 ? "" : found.Groups[1].Value + line;
            lines = lines[..found.Index] + put + lines[(found.Index + found.Length)..];
        }
        else if (line.Length > 0)
        {
            // Under the line that opens the section, indented as its other lines are.
            var indented = Indented().Match(lines);
            var header = lines.IndexOf('\n') is var end and >= 0 ? end + 1 : lines.Length;
            var opening = lines[..header];
            lines = (opening.EndsWith('\n') ? opening : opening + newline)
                + (indented.Success ? indented.Groups[1].Value : "  ") + line + lines[header..];
        }

        return text[..section.Index] + lines + text[(section.Index + section.Length)..];
    }

    // Puts the line in place of what matches, or at the end.
    private static string Placed(string text, Regex setting, string line, string newline) =>
        setting.IsMatch(text) ? setting.Replace(text, line, 1) : Appended(text, line, newline);

    internal static string Appended(string text, string lines, string newline) =>
        lines.Length == 0 || text.Length == 0 || text.EndsWith('\n') ? text + lines : text + newline + lines;

    // Keeps the file as it was when it cannot be read with the change made.
    private static EnkiduConfig Save(EnkiduPaths paths, Func<string, string, string> change)
    {
        lock (Writing)
        {
            var before = File.Exists(paths.ConfigFile) ? File.ReadAllText(paths.ConfigFile) : "";
            var newline = before.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

            OwnerOnlyFile.Write(paths.ConfigFile, change(before, newline));
            try
            {
                var saved = Load(paths);
                LastGood.Keep(paths);
                return saved;
            }
            catch (InvalidDataException)
            {
                OwnerOnlyFile.Write(paths.ConfigFile, before);
                throw;
            }
        }
    }

    // A key at the start of a line is the setting: an indented one belongs to a section, and one after # is a comment.
    [GeneratedRegex(@"^timezone[ \t]*:.*(\n|$)", RegexOptions.Multiline)]
    private static partial Regex TimeZoneLine();

    // The line that opens the section and every indented line under it, with the blank lines between them.
    [GeneratedRegex(@"^web[ \t]*:[^\n]*(\n|$)(([ \t]*\r?\n)*[ \t]+\S[^\n]*(\n|$))*", RegexOptions.Multiline)]
    private static partial Regex WebSection();

    [GeneratedRegex(@"^([ \t]+)[^ \t\r\n#]", RegexOptions.Multiline)]
    private static partial Regex Indented();

    private static WebSettings? WebOf(WebDocument? section, int servicePort, EnkiduPaths paths)
    {
        if (section is null)
        {
            return null;
        }

        var domain = section.Domain?.Trim().ToLowerInvariant() ?? "";
        if (!WebSettings.IsDomain(domain))
        {
            throw new InvalidDataException(
                $"web.domain in {paths.ConfigFile} must be a host name, such as app.example.com, or localhost, not \"{section.Domain}\".");
        }

        var port = section.Port ?? WebSettings.DefaultPort;
        if (port is < 1 or > 65535 || port == servicePort)
        {
            throw new InvalidDataException(
                $"web.port in {paths.ConfigFile} must be between 1 and 65535 and not the port of the service, not {port}.");
        }

        return new WebSettings(domain, port);
    }

    /// <summary>Whether a model is asked to answer without reasoning first.</summary>
    // Unless the file says, only the built-in model is, since some models refuse to answer that way.
    public bool SkipsReasoning(string modelId) =>
        Reasoning is null ? modelId == BuiltInDefaultModel || modelId == BuiltInCheapModel : Reasoning == "off";

    // Only OpenRouter makes pictures and writes out speech here.
    private static string OpenRouterModel(string setting, string given, string suchAs, EnkiduPaths paths)
    {
        var model = ModelId(setting, given, paths);
        return model.StartsWith($"{Models.ProviderTable.OpenRouterName}:", StringComparison.Ordinal)
            ? model
            : throw new InvalidDataException($"{setting} in {paths.ConfigFile} must be one of OpenRouter's, such as {suchAs}, not \"{model}\".");
    }

    private static List<string> ClaudeModelNames(List<string>? names, EnkiduPaths paths)
    {
        foreach (var name in names ?? [])
        {
            if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsWhiteSpace))
            {
                throw new InvalidDataException($"claude.models in {paths.ConfigFile} must be names without spaces, not \"{name}\".");
            }
        }

        return names ?? [];
    }

    private static SandboxSettings SandboxOf(SandboxSection? section, EnkiduPaths paths)
    {
        var defaults = new SandboxSettings();
        if (section is null)
        {
            return defaults;
        }

        if (section.Mode is not null && SandboxModes.Parse(section.Mode) is null)
        {
            throw new InvalidDataException($"sandbox.mode in {paths.ConfigFile} must be {SandboxModes.Names}, not \"{section.Mode}\".");
        }

        foreach (var folder in section.ReadOnly ?? [])
        {
            if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder.Trim()))
            {
                throw new InvalidDataException($"sandbox.read_only in {paths.ConfigFile} must list full paths, not \"{folder}\".");
            }
        }

        if (section.MemoryMb is < 1 || section.Processes is < 1)
        {
            throw new InvalidDataException($"sandbox.memory_mb and sandbox.processes in {paths.ConfigFile} must be at least 1.");
        }

        return new SandboxSettings(
            SandboxModes.Parse(section.Mode) ?? defaults.Mode,
            section.Network ?? defaults.Network,
            [.. (section.ReadOnly ?? []).Select(folder => Path.TrimEndingDirectorySeparator(folder.Trim()))],
            section.MemoryMb ?? defaults.MemoryMegabytes,
            section.Processes ?? defaults.Processes);
    }

    private static string ModelId(string setting, string value, EnkiduPaths paths) =>
        ModelRouter.TrySplit(value, out _, out _)
            ? value
            : throw new InvalidDataException(
                $"{setting} in {paths.ConfigFile} must be provider:model, such as {BuiltInDefaultModel}, not \"{value}\".");

    private sealed class Document
    {
        public ServiceSection? Service { get; set; }

        public ModelSection? Model { get; set; }

        public ClaudeSection? Claude { get; set; }

        public SandboxSection? Sandbox { get; set; }

        public CapsSection? Caps { get; set; }

        public ChatsSection? Chats { get; set; }

        public string? Timezone { get; set; }

        public WebDocument? Web { get; set; }
    }

    private sealed class WebDocument
    {
        public string? Domain { get; set; }

        public int? Port { get; set; }
    }

    private sealed class ChatsSection
    {
        public string? WorkingFolder { get; set; }
    }

    private sealed class CapsSection
    {
        public double? DailyUsd { get; set; }
    }

    private sealed class ServiceSection
    {
        public int? Port { get; set; }
    }

    private sealed class ModelSection
    {
        public string? Default { get; set; }

        public string? Cheap { get; set; }

        public string? Reasoning { get; set; }

        public string? Images { get; set; }

        public string? Speech { get; set; }

        public bool? TidySpeech { get; set; }
    }

    private sealed class ClaudeSection
    {
        public string? Path { get; set; }

        public List<string>? Models { get; set; }
    }

    private sealed class SandboxSection
    {
        public string? Mode { get; set; }

        public bool? Network { get; set; }

        public List<string>? ReadOnly { get; set; }

        public int? MemoryMb { get; set; }

        public int? Processes { get; set; }
    }
}
