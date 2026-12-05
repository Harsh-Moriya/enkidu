using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Enkidu.Core;

/// <summary>Settings read from <c>config.yaml</c>.</summary>
public sealed record EnkiduConfig(int ServicePort)
{
    public const int DefaultServicePort = 47318;

    /// <exception cref="InvalidDataException">The file is not valid YAML, names an unknown setting or holds a bad value.</exception>
    public static EnkiduConfig Load(EnkiduPaths paths)
    {
        var port = Read(paths.ConfigFile)?.Service?.Port ?? DefaultServicePort;
        return port is >= 1 and <= 65535
            ? new EnkiduConfig(port)
            : throw new InvalidDataException($"service.port in {paths.ConfigFile} must be between 1 and 65535, not {port}.");
    }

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
    }

    private sealed class ServiceSection
    {
        public int? Port { get; set; }
    }
}
