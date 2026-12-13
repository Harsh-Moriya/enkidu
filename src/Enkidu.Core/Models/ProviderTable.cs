namespace Enkidu.Core.Models;

/// <summary>A provider that is used with an API key, and the name its key goes by in <c>secrets.env</c> and in the environment.</summary>
public sealed record KeyedProvider(string Name, string KeyName);

/// <summary>
/// Every provider that is used with a key. What the app lets the user set, and which names a tool, a shell or a log must never
/// see, are read from here, so that a provider added to the table is covered at once.
/// </summary>
public static class ProviderTable
{
    /// <summary>Shorter than this, a value is not redacted from output (see <see cref="Secrets"/>), and no key is.</summary>
    public const int ShortestKey = 8;

    private const int LongestKey = 512;

    public static IReadOnlyList<KeyedProvider> All { get; } = [new(OpenRouterModel.ProviderName, OpenRouterModel.KeyName)];

    public static KeyedProvider? Find(string name) => All.FirstOrDefault(provider => provider.Name == name);

    public static bool IsKeyName(string name) => All.Any(provider => provider.KeyName == name);

    /// <summary>Why a value cannot be a key, or null when it can.</summary>
    public static string? KeyProblem(string key) => key switch
    {
        { Length: < ShortestKey } => $"A key is at least {ShortestKey} characters long.",
        { Length: > LongestKey } => $"A key is at most {LongestKey} characters long.",
        [var first, ..] when first is '"' or '\'' => "Write the key without quotes.",
        _ when !key.All(c => c is > ' ' and <= '~') => "A key has no spaces, line breaks or characters outside plain ASCII.",
        _ => null,
    };
}
