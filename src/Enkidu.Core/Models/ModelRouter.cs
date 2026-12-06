using Enkidu.Contracts;

namespace Enkidu.Core.Models;

/// <summary>Sends each request to the provider its model id names: <c>provider:model</c>.</summary>
/// <param name="providers">Each provider by its name.</param>
/// <param name="skipsReasoning">Says by id which models are asked to answer without reasoning when a request names no level; none when null.</param>
public sealed class ModelRouter(
    IReadOnlyDictionary<string, IChatModel> providers, Func<string, bool>? skipsReasoning = null) : IChatModel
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

        var asked = request with { Model = model, Reasoning = request.Reasoning ?? (skipsReasoning?.Invoke(request.Model) == true ? ReasoningLevels.Off : null) };
        return chosen.ReplyAsync(asked, cancellationToken);
    }
}
