using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tests;

/// <summary>A model that gives the listed replies in order, whatever it is asked, and the last one from then on.</summary>
internal sealed class ListedModel(params ModelOutput[][] replies) : IChatModel
{
    private int _asked;

    /// <summary>What the model was asked, in order.</summary>
    public ConcurrentQueue<ModelRequest> Requests { get; } = new();

    public static ModelOutput[] Says(string text, ModelUsage? usage = null) => [new ReplyText(text), new ReplyEnd("stop", usage)];

    public static ModelOutput Calls(string id, string tool, string arguments) =>
        new ReplyToolCall(new ToolCall(id, tool, arguments));

    /// <summary>Gives the replies from the first again.</summary>
    public void Rewind() => Interlocked.Exchange(ref _asked, 0);

    public async IAsyncEnumerable<ModelOutput> ReplyAsync(
        ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Requests.Enqueue(request);
        foreach (var output in replies[Math.Min(Interlocked.Increment(ref _asked), replies.Length) - 1])
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            yield return output;
        }
    }
}
