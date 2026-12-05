using System.Text;
using System.Threading.Channels;
using Enkidu.Contracts;
using Enkidu.Core.Models;

namespace Enkidu.Core.Conversations;

/// <summary>How a turn ended, for the service's log.</summary>
/// <param name="ConversationId">The conversation.</param>
/// <param name="TurnId">The turn; null when the queue itself could not be worked.</param>
/// <param name="Status">Completed, failed or interrupted.</param>
/// <param name="Error">What went wrong, if anything did.</param>
public sealed record TurnReport(Guid ConversationId, Guid? TurnId, string Status, Exception? Error);

/// <summary>Answers queued turns, one at a time within a conversation, whether or not any client is connected.</summary>
public sealed class TurnRunner(ConversationStore conversations, IChatModel model, Action<TurnReport> report)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Channel<bool>> _wakeUps = [];
    private readonly List<Task> _workers = [];
    private readonly CancellationTokenSource _stopping = new();
    private bool _stopped;

    /// <summary>Says a conversation may have a turn waiting. The queue itself is in the database.</summary>
    public void Wake(Guid conversationId)
    {
        lock (_gate)
        {
            if (_stopped)
            {
                return;
            }

            if (!_wakeUps.TryGetValue(conversationId, out var wakeUps))
            {
                // One pending wake-up is as good as many, because the worker empties the queue each time.
                wakeUps = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
                _wakeUps.Add(conversationId, wakeUps);
                var reader = wakeUps.Reader;
                // The worker outlives this call, so it must not carry the caller's context, such as a request's trace.
                using (ExecutionContext.SuppressFlow())
                {
                    _workers.Add(Task.Run(() => WorkAsync(conversationId, reader)));
                }
            }

            wakeUps.Writer.TryWrite(true);
        }
    }

    /// <summary>Interrupts running turns and waits for them to be recorded. Queued turns stay queued.</summary>
    public async Task StopAsync()
    {
        Task[] workers;
        lock (_gate)
        {
            _stopped = true;
            workers = [.. _workers];
        }

        await _stopping.CancelAsync();
        await Task.WhenAll(workers);
    }

    private async Task WorkAsync(Guid conversationId, ChannelReader<bool> wakeUps)
    {
        try
        {
            await foreach (var _ in wakeUps.ReadAllAsync(_stopping.Token))
            {
                await EmptyQueueAsync(conversationId);
            }
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
        }
    }

    private async Task EmptyQueueAsync(Guid conversationId)
    {
        try
        {
            while (!_stopping.IsCancellationRequested && conversations.NextQueuedTurn(conversationId) is { } turn)
            {
                await RunAsync(conversationId, turn);
            }
        }
        // The worker has to survive, or the conversation would stop answering until the service restarts.
        catch (Exception exception)
        {
            report(new TurnReport(conversationId, null, TurnStatuses.Failed, exception));
        }
    }

    private async Task RunAsync(Guid conversationId, QueuedTurn turn)
    {
        conversations.StartTurn(conversationId, turn.TurnId);
        try
        {
            var messageId = Guid.CreateVersion7();
            var reply = new StringBuilder();
            await foreach (var text in model.ReplyAsync(turn.Message, _stopping.Token))
            {
                reply.Append(text);
                conversations.AppendReplyChunk(conversationId, new MessageDeltaData(messageId, turn.TurnId, text));
            }

            conversations.CompleteTurn(
                conversationId, new MessageData(messageId, turn.TurnId, MessageRoles.Assistant, reply.ToString()));
            report(new TurnReport(conversationId, turn.TurnId, TurnStatuses.Completed, null));
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
            Abandon(conversationId, turn.TurnId, TurnStatuses.Interrupted, null);
        }
        catch (Exception exception)
        {
            Abandon(conversationId, turn.TurnId, TurnStatuses.Failed, exception);
        }
    }

    private void Abandon(Guid conversationId, Guid turnId, string status, Exception? error)
    {
        conversations.AbandonTurn(conversationId, turnId, status);
        report(new TurnReport(conversationId, turnId, status, error));
    }
}
