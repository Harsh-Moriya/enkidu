using Enkidu.Contracts;

namespace Enkidu.Core.Models;

/// <summary>Sends each request to the provider its model id names: <c>provider:model</c>.</summary>
public sealed class ModelRouter(IReadOnlyDictionary<string, IChatModel> providers) : IChatModel
{
    /// <summary>Splits an id at its first colon, as a model's own name may hold more of them.</summary>
    public static bool TrySplit(string id, out string provider, out string model)
    {
        var colon = id.IndexOf(':', StringComparison.Ordinal);
        provider = colon > 0 ? id[..colon] : "";
        model = colon > 0 ? id[(colon + 1)..] : "";
        return model.Length > 0;
    }

    public IAsyncEnumerable<ModelOutput> ReplyAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        if (!TrySplit(request.Model, out var provider, out var model) || !providers.TryGetValue(provider, out var chosen))
        {
            throw new ModelException(
                TurnErrorCodes.UnknownProvider,
                $"No provider serves the model \"{request.Model}\". Model ids are provider:model, "
                + $"with one of these providers: {string.Join(", ", providers.Keys)}.");
        }

        return chosen.ReplyAsync(request with { Model = model }, cancellationToken);
    }
}
