using Enkidu.Core.Conversations;
using Microsoft.Extensions.Hosting;

namespace Enkidu.Service;

/// <summary>
/// Ends running turns, then event streams, before the server starts waiting for open requests.
/// Followers receive the interrupted turns, and their streams do not hold the server open.
/// </summary>
internal sealed class ConversationShutdown(TurnRunner turns, EventLog events, ConversationTitles? titles) : IHostedLifecycleService
{
    public async Task StoppingAsync(CancellationToken cancellationToken)
    {
        await turns.StopAsync();
        if (titles is not null)
        {
            await titles.StopAsync();
        }

        events.Close();
    }

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
