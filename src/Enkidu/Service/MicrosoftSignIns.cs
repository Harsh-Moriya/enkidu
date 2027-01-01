using Enkidu.Core.Accounts;
using Enkidu.Core.Tools;
using Serilog.Core;

namespace Enkidu.Service;

/// <summary>
/// The sign-in to Microsoft under way. The user types a code on Microsoft's page, and the service asks Microsoft from time to
/// time whether they have, whether or not anyone still looks at the screen the code was on.
/// </summary>
/// <param name="signedIn">Called once the sign-in is kept.</param>
internal sealed class MicrosoftSignIns(MicrosoftAccount microsoft, TimeProvider time, Func<Task> signedIn, Logger logger) : IAsyncDisposable
{
    // One beginning or ending at a time.
    private readonly SemaphoreSlim _gate = new(1, 1);

    private Flow? _flow;

    /// <summary>The code that waits to be typed.</summary>
    public DeviceCode? Waiting => _flow is { Ended: false } flow ? flow.Code : null;

    /// <summary>Why the last sign-in did not complete.</summary>
    public string? Failed { get; private set; }

    /// <summary>Begins, in the place of one already waiting.</summary>
    /// <exception cref="ToolException">Microsoft refused it.</exception>
    public async Task<DeviceCode> StartAsync(string clientId, IReadOnlyList<string> services, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await StopAsync();
            var code = await microsoft.BeginAsync(clientId, services, cancellationToken);
            var flow = new Flow(code, new CancellationTokenSource());
            _flow = flow;
            flow.Waiter = WaitAsync(flow, clientId, services);
            return code;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Gives up on the code that waits, if one does.</summary>
    public async Task CancelAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await StopAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync() => await CancelAsync();

    private async Task StopAsync()
    {
        Failed = null;
        if (_flow is { } flow)
        {
            await flow.Stop.CancelAsync();
            await flow.Waiter!;
            flow.Stop.Dispose();
            _flow = null;
        }
    }

    private async Task WaitAsync(Flow flow, string clientId, IReadOnlyList<string> services)
    {
        try
        {
            TimeSpan? wait = flow.Code.Interval;
            while (wait is { } pause)
            {
                await Task.Delay(pause, time, flow.Stop.Token);
                if (time.GetUtcNow() > flow.Code.Until)
                {
                    throw new ToolException("The code ran out. Start again.");
                }

                wait = await microsoft.PollAsync(clientId, flow.Code, services, flow.Stop.Token);
            }

            await signedIn();
            logger.Information("The user signed in to Microsoft");
        }
        catch (OperationCanceledException) when (flow.Stop.IsCancellationRequested)
        {
        }
        catch (ToolException exception)
        {
            Failed = exception.Message;
            logger.Information("The sign-in to Microsoft did not complete");
        }
        finally
        {
            flow.Ended = true;
        }
    }

    private sealed class Flow(DeviceCode code, CancellationTokenSource stop)
    {
        public DeviceCode Code { get; } = code;

        public CancellationTokenSource Stop { get; } = stop;

        public Task? Waiter { get; set; }

        public volatile bool Ended;
    }
}
