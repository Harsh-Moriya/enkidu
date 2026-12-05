using System.Collections.Concurrent;
using System.Threading.Channels;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tests;

/// <summary>A model whose replies the test writes by hand, one per message being answered.</summary>
internal sealed class ScriptedModel : IChatModel
{
    private readonly ConcurrentDictionary<string, Channel<string>> _replies = new();

    /// <summary>Write pieces of the reply, then complete it, with an error to make the model fail.</summary>
    public ChannelWriter<string> ReplyTo(string message) => For(message).Writer;

    /// <summary>Writes the whole reply at once.</summary>
    public void Answer(string message, string reply)
    {
        ReplyTo(message).TryWrite(reply);
        ReplyTo(message).Complete();
    }

    public IAsyncEnumerable<string> ReplyAsync(string message, CancellationToken cancellationToken) =>
        For(message).Reader.ReadAllAsync(cancellationToken);

    private Channel<string> For(string message) => _replies.GetOrAdd(message, _ => Channel.CreateUnbounded<string>());
}
