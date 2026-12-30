using System.Collections;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Enkidu.Core;

/// <summary>The one way the user's YAML files are read.</summary>
internal static partial class YamlFile
{
    /// <summary>The text written so that nothing in it is read as YAML: quoted and escaped as in JSON, which YAML reads the same way.</summary>
    public static string Quoted(string value) => $"\"{JsonEncodedText.Encode(value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping)}\"";

    /// <summary>A list of such text, on one line.</summary>
    public static string Quoted(IEnumerable<string> values) => $"[{string.Join(", ", values.Select(Quoted))}]";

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
        var text = SharedFile.ReadAllText(file);
        try
        {
            return deserializer.Deserialize<T?>(text);
        }
        catch (YamlException exception)
        {
            throw new InvalidDataException(
                $"Cannot read {file}, line {exception.Start.Line}: {Problem<T>(exception, text, UnderscoredNamingConvention.Instance)}",
                exception);
        }
    }

    /// <summary>
    /// What is wrong with text that could not be read as a <typeparamref name="T"/>, in the words of the text: the
    /// library's own say what type of this program it could not make.
    /// </summary>
    public static string Problem<T>(YamlException exception, string text, INamingConvention naming)
    {
        var said = (exception.InnerException ?? exception).Message;
        if (UnknownProperty().Match(said) is { Success: true } unknown)
        {
            return $"there is no setting `{unknown.Groups[1].Value}`.";
        }

        // Text that is not YAML at all is described by where its reading stopped, which names no types.
        if (exception is SyntaxErrorException or SemanticErrorException || PathTo(text, exception.Start) is not { } path)
        {
            return said;
        }

        var type = typeof(T);
        foreach (var key in path)
        {
            var member = key is null || typeof(IDictionary).IsAssignableFrom(type)
                ? type.GenericTypeArguments.LastOrDefault()
                : type.GetProperties().FirstOrDefault(property => naming.Apply(property.Name) == key)?.PropertyType;
            if (member is null)
            {
                return said;
            }

            type = Nullable.GetUnderlyingType(member) ?? member;
        }

        var named = string.Join('.', path.OfType<string>());
        var what = named.Length == 0 ? "the file" : path[^1] is null ? $"each item of `{named}`" : $"`{named}`";
        var kind = type == typeof(string) ? "text"
            : type == typeof(bool) ? "true or false"
            : type == typeof(int) || type == typeof(long) ? "a whole number"
            : type == typeof(double) ? "a number"
            : typeof(IList).IsAssignableFrom(type) ? "a list"
            : "`name: value` lines";
        return $"{what} must be {kind}.";
    }

    // The names that lead to the value at a place in the text, with null for an item of a list; null when there is none.
    private static List<string?>? PathTo(string text, Mark at)
    {
        var yaml = new YamlStream();
        try
        {
            yaml.Load(new StringReader(text));
        }
        catch (YamlException)
        {
            return null;
        }

        // An alias can make a list or a section hold itself, so each is looked through once.
        return yaml.Documents is [var document, ..] ? PathTo(document.RootNode, at, new HashSet<YamlNode>(ReferenceEqualityComparer.Instance)) : null;
    }

    private static List<string?>? PathTo(YamlNode node, Mark at, HashSet<YamlNode> seen)
    {
        if (node.Start.Index == at.Index)
        {
            return [];
        }

        if (!seen.Add(node))
        {
            return null;
        }

        var children = node switch
        {
            YamlMappingNode mapping => mapping.Children.Select(pair => (Key: (pair.Key as YamlScalarNode)?.Value, Value: pair.Value)),
            YamlSequenceNode sequence => sequence.Children.Select(item => (Key: (string?)null, Value: item)),
            _ => [],
        };
        foreach (var (key, value) in children)
        {
            if (PathTo(value, at, seen) is { } rest)
            {
                rest.Insert(0, key);
                return rest;
            }
        }

        return null;
    }

    [GeneratedRegex("^Property '([^']*)' not found on type ")]
    private static partial Regex UnknownProperty();
}
