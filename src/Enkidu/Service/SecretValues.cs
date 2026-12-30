using Enkidu.Contracts;
using Enkidu.Core;

namespace Enkidu.Service;

/// <summary>The values the app stores for the secrets an MCP server or a custom tool names. They are written, never read back.</summary>
internal static class SecretValues
{
    private const int Longest = 4096;

    public static IReadOnlyList<SecretState> States(Secrets secrets, IEnumerable<string> names) =>
        [.. names.Select(name => new SecretState(name, secrets.FromFile(name) is not null))];

    /// <summary>What is wrong with the values given; null when they can be stored.</summary>
    /// <param name="used">The names that may be given a value, already checked to be none of Enkidu's own.</param>
    public static string? Problem(IReadOnlyDictionary<string, string>? values, IReadOnlyCollection<string> used)
    {
        foreach (var (name, value) in values ?? new Dictionary<string, string>())
        {
            if (!used.Contains(name))
            {
                return $"It does not use a secret named {name}.";
            }

            if (string.IsNullOrWhiteSpace(value) || value.Length > Longest || value.Any(c => c is '\r' or '\n' or '\0'))
            {
                return $"The value of {name} must be one line of at most {Longest} characters.";
            }
        }

        return null;
    }

    public static void Store(Secrets secrets, IReadOnlyDictionary<string, string>? values)
    {
        foreach (var (name, value) in values ?? new Dictionary<string, string>())
        {
            secrets.Set(name, value.Trim());
        }
    }
}
