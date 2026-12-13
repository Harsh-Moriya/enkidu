namespace Enkidu.Contracts;

/// <summary>Where the key of a provider is set.</summary>
public static class KeySources
{
    /// <summary>A line of <c>secrets.env</c>, which the app can change.</summary>
    public const string File = "file";

    /// <summary>An environment variable of the service, which wins over the file and which the app cannot change.</summary>
    public const string Environment = "environment";
}

/// <summary>A provider of models. The key it is used with is never sent.</summary>
/// <param name="Name">The provider, as it starts a model id.</param>
/// <param name="KeyName">The name of its key in <c>secrets.env</c> and in the environment; null for a provider that needs none.</param>
/// <param name="KeySource">One of <see cref="KeySources"/>; null when no key is set, and for a provider that needs none.</param>
/// <param name="Untried">Whether Enkidu has so far been tried only against a stand-in for the provider, and not against the provider itself.</param>
public sealed record ProviderInfo(string Name, string? KeyName, string? KeySource, bool Untried = false);

public sealed record ProviderList(IReadOnlyList<ProviderInfo> Items);

/// <summary>The key to store for a provider.</summary>
public sealed record SetKeyRequest(string Key);
