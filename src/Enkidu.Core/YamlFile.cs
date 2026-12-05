using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Enkidu.Core;

/// <summary>The one way the user's YAML files are read.</summary>
internal static class YamlFile
{
    /// <summary>What the file holds; null when there is no file or it holds only comments.</summary>
    /// <exception cref="InvalidDataException">The file is not valid YAML, or names something unknown or twice.</exception>
    public static T? Read<T>(string file)
        where T : class
    {
        if (!File.Exists(file))
        {
            return null;
        }

        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(UnderscoredNamingConvention.Instance)
            .WithDuplicateKeyChecking()
            .Build();
        try
        {
            return deserializer.Deserialize<T?>(SharedFile.ReadAllText(file));
        }
        catch (YamlException exception)
        {
            throw new InvalidDataException(
                $"Cannot read {file}, line {exception.Start.Line}: {(exception.InnerException ?? exception).Message}",
                exception);
        }
    }
}
