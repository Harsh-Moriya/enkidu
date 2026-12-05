using PrettyPrompt;
using PrettyPrompt.Consoles;

namespace Enkidu.Cli;

/// <summary>
/// The prompt at a terminal. A message can be edited and span lines, and the up arrow recalls what was typed
/// earlier in this run.
/// </summary>
internal sealed class LineEditor : IAsyncDisposable
{
    private static readonly TimeSpan BetweenLooks = TimeSpan.FromMilliseconds(50);

    private readonly Keys _keys = new();
    private readonly WatchedConsole _console;
    private readonly Prompt _prompt;
    private CancellationTokenSource? _stopLooking;
    private Task _looking = Task.CompletedTask;

    /// <param name="console">The terminal; null for the process's own.</param>
    public LineEditor(IConsole? console = null)
    {
        _console = new WatchedConsole(console ?? new SystemConsole());
        _prompt = new Prompt(callbacks: _keys, console: _console, configuration: new PromptConfiguration(prompt: "> "));
    }

    /// <summary>Ends with null on Ctrl+D or Ctrl+C with nothing typed. Takes no notice of cancellation.</summary>
    public async Task<ChatEntry?> ReadAsync(CancellationToken cancellationToken)
    {
        await StopLookingAsync();
        var result = await _prompt.ReadLineAsync();
        if (result.IsSuccess)
        {
            // The editor sees Ctrl+C after a message is entered; Esc is looked for here until the next prompt.
            var interrupted = CancellationTokenSource.CreateLinkedTokenSource(result.CancellationToken);
            _stopLooking = new CancellationTokenSource();
            _looking = LookForEscapeAsync(interrupted, _stopLooking.Token);
            return new ChatEntry(result.Text.ReplaceLineEndings("\n"), interrupted.Token);
        }

        // Ctrl+C throws away what was typed, and leaves only when there was nothing to throw away.
        return _keys.Discarded ? new ChatEntry("") : null;
    }

    public async ValueTask DisposeAsync()
    {
        await StopLookingAsync();
        await _prompt.DisposeAsync();
    }

    private async Task LookForEscapeAsync(CancellationTokenSource interrupted, CancellationToken until)
    {
        using (interrupted)
        {
            while (!until.IsCancellationRequested)
            {
                if (_console.TakeEscape())
                {
                    await interrupted.CancelAsync();
                }

                await Task.Delay(BetweenLooks, until).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private async Task StopLookingAsync()
    {
        if (_stopLooking is { } stop)
        {
            await stop.CancelAsync();
            await _looking;
            stop.Dispose();
            _stopLooking = null;
        }
    }

    private sealed class Keys : PromptCallbacks
    {
        private static readonly ConsoleKeyInfo CtrlC = new('\u0003', ConsoleKey.C, shift: false, alt: false, control: true);

        /// <summary>Whether the latest Ctrl+C found something typed.</summary>
        public bool Discarded { get; private set; }

        protected override Task<KeyPress> TransformKeyPressAsync(
            string text, int caret, KeyPress keyPress, CancellationToken cancellationToken)
        {
            if (keyPress.ConsoleKeyInfo is { Modifiers: ConsoleModifiers.Control, Key: var key })
            {
                // On an empty prompt Ctrl+D ends the input, as in a shell. The editor has no such key of its own.
                if (key == ConsoleKey.D && text.Length == 0)
                {
                    keyPress = new KeyPress(CtrlC);
                    Discarded = false;
                }
                else if (key == ConsoleKey.C)
                {
                    Discarded = text.Length > 0;
                }
            }

            return Task.FromResult(keyPress);
        }
    }
}
