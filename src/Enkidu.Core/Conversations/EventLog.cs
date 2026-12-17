using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Storage;

namespace Enkidu.Core.Conversations;

/// <summary>The numbered events of every conversation: stored, then handed to whoever is following.</summary>
public sealed class EventLog(Database database, TimeProvider time)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, List<Channel<ConversationEvent>>> _followers = [];
    private bool _closed;

    /// <summary>Told of each event as it is stored, in order of its number. It must return quickly: the log is locked while it runs.</summary>
    public event Action<ConversationEvent>? Appended;

    /// <summary>Told that the last follower of a conversation left. It must return quickly: the log is locked while it runs.</summary>
    public event Action<Guid>? Unwatched;

    /// <summary>How many followers a conversation has now.</summary>
    public int Followers(Guid conversationId)
    {
        lock (_gate)
        {
            return _followers.TryGetValue(conversationId, out var followers) ? followers.Count : 0;
        }
    }

    /// <summary>The stored events numbered above <paramref name="after"/>, in order.</summary>
    public IReadOnlyList<ConversationEvent> Read(Guid conversationId, long after)
    {
        using var connection = database.Open();
        return connection
            .Query<StoredEvent>(
                "SELECT seq, type, data, created_at FROM events WHERE conversation_id = @conversationId AND seq > @after ORDER BY seq",
                new { conversationId, after })
            .Select(stored => new ConversationEvent(
                stored.Seq, stored.Type, conversationId, stored.CreatedAt, ParseData(stored.Data)))
            .ToArray();
    }

    /// <summary>Yields the events numbered above <paramref name="after"/>: stored ones first, then new ones as they happen.</summary>
    public async IAsyncEnumerable<ConversationEvent> FollowAsync(
        Guid conversationId,
        long after,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        // Listen before reading, so an event committed in between shows up in at least one of the two.
        // Its number tells when it shows up in both.
        var live = AddFollower(conversationId);
        try
        {
            var last = after;
            foreach (var stored in Read(conversationId, after))
            {
                last = stored.Seq;
                yield return stored;
            }

            await foreach (var next in live.Reader.ReadAllAsync(cancellationToken))
            {
                if (next.Seq > last)
                {
                    last = next.Seq;
                    yield return next;
                }
            }
        }
        finally
        {
            RemoveFollower(conversationId, live);
        }
    }

    /// <summary>Ends every follower once it has what was already sent. Later followers get only stored events.</summary>
    public void Close()
    {
        lock (_gate)
        {
            _closed = true;
            foreach (var follower in _followers.Values.SelectMany(followers => followers))
            {
                follower.Writer.TryComplete();
            }
        }
    }

    /// <summary>Runs <paramref name="change"/> in one transaction, then hands the events it appended to followers.</summary>
    internal T Write<T>(Func<EventWrite, T> change)
    {
        // Held across commit and delivery, so followers receive events in the order of their numbers.
        lock (_gate)
        {
            using var connection = database.Open();
            using var transaction = connection.BeginTransaction();
            var write = new EventWrite(connection, transaction, time.GetUtcNow());
            var result = change(write);
            transaction.Commit();

            foreach (var appended in write.Appended)
            {
                foreach (var follower in _followers.GetValueOrDefault(appended.ConversationId) ?? [])
                {
                    follower.Writer.TryWrite(appended);
                }

                Appended?.Invoke(appended);
            }

            return result;
        }
    }

    internal static JsonElement ParseData(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private Channel<ConversationEvent> AddFollower(Guid conversationId)
    {
        var channel = Channel.CreateUnbounded<ConversationEvent>();
        lock (_gate)
        {
            if (_closed)
            {
                channel.Writer.Complete();
            }
            else if (_followers.TryGetValue(conversationId, out var followers))
            {
                followers.Add(channel);
            }
            else
            {
                _followers[conversationId] = [channel];
            }
        }

        return channel;
    }

    private void RemoveFollower(Guid conversationId, Channel<ConversationEvent> channel)
    {
        lock (_gate)
        {
            if (_followers.TryGetValue(conversationId, out var followers) && followers.Remove(channel) && followers.Count == 0)
            {
                _followers.Remove(conversationId);
                if (!_closed)
                {
                    Unwatched?.Invoke(conversationId);
                }
            }
        }
    }

    private sealed record StoredEvent(long Seq, string Type, string Data, DateTimeOffset CreatedAt);
}
