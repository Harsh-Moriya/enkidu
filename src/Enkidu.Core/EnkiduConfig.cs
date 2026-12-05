using Enkidu.Core.Models;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Enkidu.Core;

/// <summary>Settings read from <c>config.yaml</c>.</summary>
/// <param name="ServicePort">The port the service listens on.</param>
/// <param name="DefaultModel">Answers conversations that name no model of their own.</param>
/// <param name="CheapModel">For small jobs done on the side.</param>
/// <param name="Reasoning"><c>off</c> or <c>default</c> for every model; null when the file says neither.</param>
public sealed record EnkiduConfig(int ServicePort, string DefaultModel, string CheapModel, string? Reasoning)
{
    public const int DefaultServicePort = 47318;

    public const string BuiltInDefaultModel = "openrouter:deepseek/deepseek-v4.1-flash";

    public const string BuiltInCheapModel = "openrouter:deepseek/deepseek-v4.1-flash";

    /// <exception cref="InvalidDataException">The file is not valid YAML, names an unknown setting or holds a bad value.</exception>
    public static EnkiduConfig Load(EnkiduPaths paths)
    {
        var document = Read(paths.ConfigFile);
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

        return new EnkiduConfig(
            port,
            ModelId("model.default", document?.Model?.Default ?? BuiltInDefaultModel, paths),
            ModelId("model.cheap", document?.Model?.Cheap ?? BuiltInCheapModel, paths),
            reasoning);
    }

    /// <summary>Whether a model is asked to answer without reasoning first.</summary>
    // Unless the file says, only the built-in model is, since some models refuse to answer that way.
    public bool SkipsReasoning(string modelId) =>
        Reasoning is null ? modelId == BuiltInDefaultModel || modelId == BuiltInCheapModel : Reasoning == "off";

    private static string ModelId(string setting, string value, EnkiduPaths paths) =>
        ModelRouter.TrySplit(value, out _, out _)
            ? value
            : throw new InvalidDataException(
                $"{setting} in {paths.ConfigFile} must be provider:model, such as {BuiltInDefaultModel}, not \"{value}\".");

    private static Document? Read(string file)
    {
        if (!File.Exists(file))
        {
            return null;
        }

        var deserializer = new DeserializerBuilder().WithNamingConvention(UnderscoredNamingConvention.Instance).Build();
        try
        {
            // A file holding only comments deserializes to null.
            return deserializer.Deserialize<Document?>(SharedFile.ReadAllText(file));
        }
        catch (YamlException exception)
        {
            throw new InvalidDataException(
                $"Cannot read {file}, line {exception.Start.Line}: {(exception.InnerException ?? exception).Message}",
                exception);
        }
    }

    private sealed class Document
    {
        public ServiceSection? Service { get; set; }

        public ModelSection? Model { get; set; }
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
    }
}
