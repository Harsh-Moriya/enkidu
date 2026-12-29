namespace Enkidu.Core.Models;

/// <summary>
/// The model for jobs on the side of a chat, such as its title and the summaries that make room in it: the cheap model, or,
/// while the provider of that has no key, the model of the chat itself, which has one if the chat can be answered at all.
/// </summary>
/// <param name="Cheap">Gives the cheap model, as <c>provider:model</c>, which may change while the service runs.</param>
/// <param name="Usable">Says whether a model can be asked now; every model can when null.</param>
public sealed record SideModel(Func<string> Cheap, Func<string, bool>? Usable = null)
{
    /// <param name="chatModel">The model of the chat the job is for.</param>
    public string For(string chatModel)
    {
        var cheap = Cheap();
        return Usable is null || Usable(cheap) ? cheap : chatModel;
    }
}
