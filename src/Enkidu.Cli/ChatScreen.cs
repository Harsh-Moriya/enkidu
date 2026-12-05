using Spectre.Console;

namespace Enkidu.Cli;

/// <summary>
/// Everything a chat writes. Text is filtered here, so nothing a model or a provider sends can steer the terminal.
/// </summary>
/// <param name="output">Where the text goes.</param>
/// <param name="styles">The same place as a terminal that can show colors; null when the output is not one.</param>
internal sealed class ChatScreen(TextWriter output, IAnsiConsole? styles = null)
{
    private static readonly Style Dim = new(decoration: Decoration.Dim);
    private static readonly Style Yellow = new(Color.Yellow);
    private static readonly Style Red = new(Color.Red);

    /// <summary>Writes text without ending the line, such as a piece of a reply.</summary>
    public async Task WriteAsync(string text, CancellationToken cancellationToken)
    {
        await output.WriteAsync(TerminalText.Clean(text));
        await output.FlushAsync(cancellationToken);
    }

    public Task LineAsync(string text = "") => output.WriteLineAsync(TerminalText.Clean(text));

    /// <summary>A line about how to use the chat.</summary>
    public Task HintAsync(string text) => StyledAsync(text, Dim);

    /// <summary>A line saying that something did not go as asked.</summary>
    public Task NoticeAsync(string text) => StyledAsync(text, Yellow);

    /// <summary>A line saying that something failed.</summary>
    public Task FailureAsync(string text) => StyledAsync(text, Red);

    private Task StyledAsync(string text, Style style)
    {
        if (styles is null)
        {
            return LineAsync(text);
        }

        // Given as text, so that brackets in it are not read as markup.
        styles.Write(new Text(TerminalText.Clean(text) + "\n", style));
        return Task.CompletedTask;
    }
}
