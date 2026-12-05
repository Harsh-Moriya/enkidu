using System.Runtime.CompilerServices;

namespace Enkidu.Core.Models;

/// <summary>Stands in for a language model: answers anything with the same text, word by word.</summary>
public sealed class FakeModel(TimeSpan delayPerWord, TimeProvider time) : IChatModel
{
    public const string Reply = "This is a canned reply from Enkidu's built-in fake model. No language model is connected.";

    public async IAsyncEnumerable<string> ReplyAsync(string message, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var separator = "";
        foreach (var word in Reply.Split(' '))
        {
            await Task.Delay(delayPerWord, time, cancellationToken);
            yield return separator + word;
            separator = " ";
        }
    }
}
