using Enkidu.Contracts;
using Enkidu.Core.Models;

namespace Enkidu.Core.Conversations;

/// <summary>How a turn ended, or what went wrong while working on it, for the service's log.</summary>
/// <param name="ConversationId">The conversation.</param>
/// <param name="TurnId">The turn; null when the queue itself could not be worked.</param>
/// <param name="Status">Completed, failed or interrupted.</param>
/// <param name="Error">What went wrong, if anything did.</param>
/// <param name="RetryIn">How soon a step that failed is tried again; null when there is nothing to retry.</param>
public sealed record TurnReport(Guid ConversationId, Guid? TurnId, string Status, Exception? Error, TimeSpan? RetryIn = null);

/// <summary>Answers queued turns, one at a time within a conversation, whether or not any client is connected.</summary>
/// <param name="conversations">The turns and what is said in them.</param>
/// <param name="agent">Answers each turn.</param>
/// <param name="defaultModel">Gives the model that answers conversations that name none of their own.</param>
/// <param name="report">Told how each turn ended, for the log.</param>
/// <param name="answered">Told of a conversation whenever a turn in it has been answered.</param>
/// <param name="scopes">Gives the agent a turn is answered by, whose model answers when the conversation names none; null leaves that to the default.</param>
public sealed class TurnRunner(
    ConversationStore conversations,
    AgentLoop agent,
    Func<string> defaultModel,
    Action<TurnReport> report,
    Action<Guid>? answered = null,
    Func<QueuedTurn, TurnScope>? scopes = null)
{
    private static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LongestRetry = TimeSpan.FromSeconds(30);

    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Task> _workers = [];
    private readonly HashSet<Guid> _woken = [];
    private readonly Dictionary<Guid, CancellationTokenSource> _answering = [];
    private readonly Dictionary<Guid, TaskCompletionSource> _ending = [];
    private readonly CancellationTokenSource _stopping = new();
    private bool _stopped;

    /// <summary>The conversations that have a worker at the moment.</summary>
    internal int WorkingConversations
    {
        get
        {
            lock (_gate)
            {
                return _workers.Count;
            }
        }
    }

    /// <summary>Says a conversation may have a turn waiting. The queue itself is in the database.</summary>
    public void Wake(Guid conversationId)
    {
        lock (_gate)
        {
            if (_stopped)
            {
                return;
            }

            // One pending wake-up is as good as many, because the worker empties the queue each time.
            _woken.Add(conversationId);
            if (_workers.ContainsKey(conversationId))
            {
                return;
            }

            // The worker outlives this call, so it must not carry the caller's context, such as a request's trace.
            using (ExecutionContext.SuppressFlow())
            {
                _workers.Add(conversationId, Task.Run(() => WorkAsync(conversationId)));
            }
        }
    }

    /// <summary>Wakes a conversation and returns once nothing is waiting in it, or at once when the runner is stopping.</summary>
    public Task RunQueuedAsync(Guid conversationId)
    {
        Wake(conversationId);
        // A worker is gone only when it has emptied the queue.
        lock (_gate)
        {
            return _workers.GetValueOrDefault(conversationId) ?? Task.CompletedTask;
        }
    }

    /// <summary>
    /// Wakes a conversation and returns once the turn has ended, or once nothing is waiting in it, as when the runner is
    /// stopping. Turns queued after it, such as a message the user adds to a chat that holds handed work, are not waited for.
    /// </summary>
    public async Task RunUntilEndOfAsync(Guid conversationId, Guid turnId)
    {
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _ending[turnId] = ended;
        }

        try
        {
            await Task.WhenAny(ended.Task, RunQueuedAsync(conversationId));
        }
        finally
        {
            lock (_gate)
            {
                _ending.Remove(turnId);
            }
        }
    }

    /// <summary>
    /// Ends a turn early, as interrupted. A waiting turn has ended when this returns; a running one is told to
    /// stop. A turn that is over is left as it is.
    /// </summary>
    public async Task CancelAsync(Guid conversationId, Guid turnId)
    {
        if (conversations.CancelQueuedTurn(conversationId, turnId))
        {
            Ended(turnId);
            return;
        }

        var cancelled = Task.CompletedTask;
        lock (_gate)
        {
            if (_answering.TryGetValue(turnId, out var turn))
            {
                // Marks it cancelled here and now, and runs what that sets off outside the lock.
                cancelled = turn.CancelAsync();
            }
        }

        await cancelled;
    }

    /// <summary>
    /// Lets <see cref="CancelAsync"/> end a turn that is answered outside this runner, as a task's job is: the source is
    /// cancelled when the turn is. Ends when the returned registration is disposed.
    /// </summary>
    internal IDisposable Adopt(Guid turnId, CancellationTokenSource cancel)
    {
        lock (_gate)
        {
            _answering[turnId] = cancel;
        }

        return new Adoption(() =>
        {
            lock (_gate)
            {
                _answering.Remove(turnId);
            }
        });
    }

    private sealed class Adoption(Action end) : IDisposable
    {
        public void Dispose() => end();
    }

    /// <summary>Interrupts running turns and waits for them to be recorded. Queued turns stay queued.</summary>
    public async Task StopAsync()
    {
        Task[] workers;
        lock (_gate)
        {
            _stopped = true;
            workers = [.. _workers.Values];
        }

        await _stopping.CancelAsync();
        await Task.WhenAll(workers);
    }

    private async Task WorkAsync(Guid conversationId)
    {
        try
        {
            while (TakeWakeUp(conversationId))
            {
                await UntilDoneAsync(conversationId, null, () => EmptyQueueAsync(conversationId));
            }
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
        }
    }

    // Retiring the worker in the same step as finding nothing to do leaves no wake-up unanswered.
    private bool TakeWakeUp(Guid conversationId)
    {
        lock (_gate)
        {
            if (!_stopped && _woken.Remove(conversationId))
            {
                return true;
            }

            _workers.Remove(conversationId);
            return false;
        }
    }

    private async Task EmptyQueueAsync(Guid conversationId)
    {
        while (!_stopping.IsCancellationRequested && conversations.NextQueuedTurn(conversationId) is { } turn)
        {
            await RunAsync(conversationId, turn);
        }
    }

    private async Task RunAsync(Guid conversationId, QueuedTurn turn)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
        // Listed before the turn is marked running, so that a running turn can always be cancelled.
        lock (_gate)
        {
            _answering[turn.TurnId] = cancel;
        }

        try
        {
            var modelId = turn.Model ?? scopes?.Invoke(turn).Agent.Model ?? defaultModel();
            if (!conversations.StartTurn(conversationId, turn.TurnId, modelId))
            {
                return;
            }

            await agent.AnswerAsync(conversationId, turn, modelId, cancel.Token);
            report(new TurnReport(conversationId, turn.TurnId, TurnStatuses.Completed, null));
            answered?.Invoke(conversationId);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            await AbandonAsync(conversationId, turn.TurnId, TurnStatuses.Interrupted, null);
        }
        catch (Exception exception)
        {
            await AbandonAsync(conversationId, turn.TurnId, TurnStatuses.Failed, exception);
        }
        finally
        {
            lock (_gate)
            {
                _answering.Remove(turn.TurnId);
            }

            // Its end is recorded by now, whichever way it went.
            Ended(turn.TurnId);
        }
    }

    private void Ended(Guid turnId)
    {
        lock (_gate)
        {
            if (_ending.Remove(turnId, out var ended))
            {
                ended.TrySetResult();
            }
        }
    }

    // Clients wait for a turn's end, so recording it is not given up while the service runs.
    private Task AbandonAsync(Guid conversationId, Guid turnId, string status, Exception? error)
    {
        report(new TurnReport(conversationId, turnId, status, error));
        var shown = error is null ? null : Explain(error);
        return UntilDoneAsync(conversationId, turnId, () =>
        {
            conversations.AbandonTurn(conversationId, turnId, status, shown);
            return Task.CompletedTask;
        });
    }

    internal static TurnError Explain(Exception error) => error switch
    {
        ModelException { ProviderMessage: { } said } failure =>
            new TurnError(failure.Code, $"{failure.Message} The provider said: {said}"),
        ModelException failure => new TurnError(failure.Code, failure.Message),
        _ => new TurnError(TurnErrorCodes.InternalError, "The service log has the details."),
    };

    /// <summary>
    /// Repeats a step until it succeeds, waiting longer after each failure. A stopping service tries once
    /// and leaves the rest to its next start.
    /// </summary>
    private async Task UntilDoneAsync(Guid conversationId, Guid? turnId, Func<Task> step)
    {
        var delay = FirstRetry;
        while (true)
        {
            try
            {
                await step();
                return;
            }
            // A wait cancelled inside the step is the service stopping, not a fault.
            catch (Exception exception) when (exception is not OperationCanceledException || !_stopping.IsCancellationRequested)
            {
                var stopping = _stopping.IsCancellationRequested;
                report(new TurnReport(conversationId, turnId, TurnStatuses.Failed, exception, stopping ? null : delay));
                if (stopping)
                {
                    return;
                }
            }

            await Task.Delay(delay, _stopping.Token);
            delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, LongestRetry.Ticks));
        }
    }
}
