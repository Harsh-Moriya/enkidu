namespace Enkidu.Contracts;

/// <summary>Where the key of a provider is set.</summary>
public static class KeySources
{
    /// <summary>A line of <c>secrets.env</c>, which the app can change.</summary>
    public const string File = "file";

    /// <summary>An environment variable of the service, which wins over the file and which the app cannot change.</summary>
    public const string Environment = "environment";
}

/// <summary>A provider that is used with an API key. The key itself is never sent.</summary>
/// <param name="Name">The provider, as it starts a model id.</param>
/// <param name="KeyName">The name of its key in <c>secrets.env</c> and in the environment.</param>
/// <param name="KeySource">One of <see cref="KeySources"/>; null when no key is set.</param>
public sealed record ProviderInfo(string Name, string KeyName, string? KeySource);

public sealed record ProviderList(IReadOnlyList<ProviderInfo> Items);

/// <summary>The key to store for a provider.</summary>
public sealed record SetKeyRequest(string Key);
