using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tests;

/// <summary>A model whose replies the test writes by hand, one per message being answered.</summary>
internal sealed class ScriptedModel : IChatModel
{
    private readonly ConcurrentDictionary<string, Channel<string>> _replies = new();

    /// <summary>What the model was asked, in order.</summary>
    public ConcurrentQueue<ModelRequest> Requests { get; } = new();

    /// <summary>Reported at the end of every reply.</summary>
    public ModelUsage? Usage { get; set; }

    /// <summary>Write pieces of the reply, then complete it, with an error to make the model fail.</summary>
    public ChannelWriter<string> ReplyTo(string message) => For(message).Writer;

    /// <summary>Writes the whole reply at once.</summary>
    public void Answer(string message, string reply)
    {
        ReplyTo(message).TryWrite(reply);
        ReplyTo(message).Complete();
    }

    public async IAsyncEnumerable<ModelOutput> ReplyAsync(
        ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Requests.Enqueue(request);
        await foreach (var piece in For(request.Messages[^1].Content).Reader.ReadAllAsync(cancellationToken))
        {
            yield return new ReplyText(piece);
        }

        yield return new ReplyEnd("stop", Usage);
    }

    private Channel<string> For(string message) => _replies.GetOrAdd(message, _ => Channel.CreateUnbounded<string>());
}
