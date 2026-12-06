using System.Text;
using PrettyPrompt;
using PrettyPrompt.Consoles;
using Spectre.Console;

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
    // Cancelled when the user asks for the latest message to be given up.
    private CancellationTokenSource? _interrupted;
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
        await EndMessageAsync();
        var result = await _prompt.ReadLineAsync();
        if (result.IsSuccess)
        {
            // The editor sees Ctrl+C after a message is entered; Esc is looked for here until the next prompt.
            _interrupted = CancellationTokenSource.CreateLinkedTokenSource(result.CancellationToken);
            StartLooking();
            return new ChatEntry(result.Text.ReplaceLineEndings("\n"), _interrupted.Token);
        }

        // Ctrl+C throws away what was typed, and leaves only when there was nothing to throw away.
        return _keys.Discarded ? new ChatEntry("") : null;
    }

    /// <summary>
    /// Reads an answer to a question put about the latest message. Only keys pressed after it is prompted for
    /// count, so that typing ahead never answers; the others wait for the next prompt. Esc gives the message up,
    /// as it does while a reply arrives, and the reading goes on until it is cancelled.
    /// </summary>
    public async Task<string?> AnswerAsync(CancellationToken cancellationToken)
    {
        await StopLookingAsync();
        try
        {
            if (_console.TakeEscape())
            {
                await _interrupted!.CancelAsync();
            }

            _console.Write("? ");
            var typed = new StringBuilder();
            while (true)
            {
                while (_console.TakeNewKey() is { } key)
                {
                    if (key.Key == ConsoleKey.Enter)
                    {
                        _console.WriteLine("");
                        return typed.ToString();
                    }

                    if (key.Key == ConsoleKey.Escape)
                    {
                        await _interrupted!.CancelAsync();
                    }
                    else if (key.Key == ConsoleKey.Backspace && typed.Length > 0)
                    {
                        typed.Length--;
                        _console.Write("\b \b");
                    }
                    else if (!char.IsControl(key.KeyChar))
                    {
                        typed.Append(key.KeyChar);
                        _console.Write(key.KeyChar.ToString());
                    }
                }

                await Task.Delay(BetweenLooks, cancellationToken);
            }
        }
        finally
        {
            StartLooking();
        }
    }

    /// <summary>
    /// Picks one of the labels with the arrow keys, or by typing part of one, and returns its index. The keys are the
    /// picker's alone while it is shown.
    /// </summary>
    public async Task<int> ChooseAsync(string title, IReadOnlyList<string> labels, CancellationToken cancellationToken)
    {
        await StopLookingAsync();
        try
        {
            var prompt = new SelectionPrompt<int>()
                .Title(Markup.Escape(title))
                .PageSize(12)
                .EnableSearch()
                .SearchPlaceholderText("(type to narrow the list)")
                .UseConverter(index => Markup.Escape(TerminalText.Clean(labels[index])))
                .AddChoices(Enumerable.Range(0, labels.Count));
            return await prompt.ShowAsync(AnsiConsole.Console, cancellationToken);
        }
        finally
        {
            StartLooking();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await EndMessageAsync();
        await _prompt.DisposeAsync();
    }

    private void StartLooking()
    {
        _stopLooking = new CancellationTokenSource();
        _looking = LookForEscapeAsync(_interrupted!, _stopLooking.Token);
    }

    private async Task LookForEscapeAsync(CancellationTokenSource interrupted, CancellationToken until)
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

    private async Task EndMessageAsync()
    {
        await StopLookingAsync();
        _interrupted?.Dispose();
        _interrupted = null;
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
