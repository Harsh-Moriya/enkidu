using Enkidu.Contracts;

namespace Enkidu.Core.Models;

/// <summary>A model as its provider describes it.</summary>
/// <param name="SupportsTools">Whether it can call tools, which every turn of Enkidu needs.</param>
public sealed record CatalogEntry(ModelInfo Info, bool SupportsTools);

/// <summary>What a catalog knows of a model id.</summary>
public enum ModelLookup
{
    Found,

    /// <summary>The provider lists it, but it cannot call tools.</summary>
    NoTools,

    Unknown,

    /// <summary>The provider's list could not be had, so nothing is known.</summary>
    Unavailable,
}

/// <summary>The provider's list could not be fetched, and there is none from before.</summary>
public sealed class ModelCatalogException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The models of every provider, fetched when first asked for and kept for an hour. A provider that cannot be reached
/// is served from what was fetched before, and when there is nothing, it is left out, not asked again for a minute, and
/// reported the first time.
/// </summary>
/// <param name="sources">Fetches each provider's models, by provider name.</param>
/// <param name="available">Says whether a provider can be used now.</param>
/// <param name="failed">Told which provider could not be fetched, and why.</param>
/// <param name="listable">Says whether a provider's list can be fetched now, which for one that lists only to a key is when a key is set; every list can when null.</param>
public sealed class ModelCatalog(
    IReadOnlyDictionary<string, Func<CancellationToken, Task<IReadOnlyList<CatalogEntry>>>> sources,
    Func<string, bool> available,
    TimeProvider time,
    Action<string, Exception> failed,
    Func<string, bool>? listable = null)
{
    private static readonly TimeSpan KeptFor = TimeSpan.FromHours(1);

    private static readonly TimeSpan FailedFor = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _fetching = new(1, 1);
    private readonly Dictionary<string, (DateTimeOffset At, IReadOnlyList<CatalogEntry> Entries)> _kept = [];

    // Providers with no list from before whose last fetch failed, and when.
    private readonly Dictionary<string, DateTimeOffset> _failedAt = [];

    /// <summary>The models that can call tools, by id.</summary>
    /// <exception cref="ModelCatalogException">No provider's list could be had.</exception>
    public async Task<IReadOnlyList<ModelInfo>> ListAsync(CancellationToken cancellationToken)
    {
        var models = new List<ModelInfo>();
        Exception? lastFailure = null;
        foreach (var provider in sources.Keys)
        {
            try
            {
                models.AddRange(
                    (await EntriesAsync(provider, cancellationToken))
                    .Where(entry => entry.SupportsTools)
                    .Select(entry => entry.Info with { Available = available(provider) }));
            }
            catch (ModelCatalogException failure)
            {
                lastFailure = failure;
            }
        }

        // A provider that is down is left out, unless that leaves nothing to show.
        if (models.Count == 0 && lastFailure is not null)
        {
            throw lastFailure;
        }

        return [.. models.OrderBy(model => model.Id, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Looks a model up by its <c>provider:model</c> id.</summary>
    public async Task<(ModelLookup Result, ModelInfo? Model)> FindAsync(string id, CancellationToken cancellationToken)
    {
        if (!ModelRouter.TrySplit(id, out var provider, out _) || !sources.ContainsKey(provider))
        {
            return (ModelLookup.Unknown, null);
        }

        try
        {
            var entry = (await EntriesAsync(provider, cancellationToken))
                .FirstOrDefault(entry => string.Equals(entry.Info.Id, id, StringComparison.Ordinal));
            return entry is null
                ? (ModelLookup.Unknown, null)
                : (entry.SupportsTools ? ModelLookup.Found : ModelLookup.NoTools, entry.Info with { Available = available(provider) });
        }
        catch (ModelCatalogException)
        {
            return (ModelLookup.Unavailable, null);
        }
    }

    private async Task<IReadOnlyList<CatalogEntry>> EntriesAsync(string provider, CancellationToken cancellationToken)
    {
        // Asked again once a key is set, and not before, so that a provider with none is not asked at every listing.
        if (listable?.Invoke(provider) == false)
        {
            return [];
        }

        await _fetching.WaitAsync(cancellationToken);
        try
        {
            var now = time.GetUtcNow();
            var held = _kept.TryGetValue(provider, out var kept);
            if (held && now - kept.At < KeptFor)
            {
                return kept.Entries;
            }

            var unfetched = $"The list of {provider} models could not be fetched.";
            var down = _failedAt.TryGetValue(provider, out var at);
            if (down && now - at < FailedFor)
            {
                throw new ModelCatalogException(unfetched);
            }

            try
            {
                var fetched = await sources[provider](cancellationToken);
                _kept[provider] = (now, fetched);
                _failedAt.Remove(provider);
                return fetched;
            }
            catch (Exception failure) when (failure is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                if (!down)
                {
                    failed(provider, failure);
                }

                if (held)
                {
                    // Not asked again for a while, so that a provider that is down does not slow every request.
                    _kept[provider] = (now, kept.Entries);
                    return kept.Entries;
                }

                _failedAt[provider] = now;
                throw new ModelCatalogException(unfetched, failure);
            }
        }
        finally
        {
            _fetching.Release();
        }
    }
}
