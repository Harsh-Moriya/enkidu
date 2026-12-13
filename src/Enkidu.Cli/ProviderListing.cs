using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>How the providers that are used with a key are shown.</summary>
internal static class ProviderListing
{
    public static IEnumerable<string> Lines(ProviderList providers)
    {
        foreach (var provider in providers.Items)
        {
            var state = provider.KeySource switch
            {
                _ when provider.KeyName is null => "needs no key",
                KeySources.File => "key set in secrets.env",
                KeySources.Environment => $"key set by the environment variable {provider.KeyName}",
                _ => $"no key. Set one with: enkidu providers add {provider.Name}",
            };
            yield return $"{provider.Name}  {state}{(provider.Untried ? "  (not yet tried against the real service)" : "")}";
        }
    }
}
