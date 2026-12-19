namespace Enkidu.Cli;

/// <summary>Something typed into a chat.</summary>
/// <param name="Text">What was typed, with its lines divided by line feeds.</param>
/// <param name="Interrupted">Cancelled if the user asks, while this is being dealt with, for it to stop.</param>
internal sealed record ChatEntry(string Text, CancellationToken Interrupted = default);

/// <summary>Reads what is typed next; null when the typing is over.</summary>
internal delegate Task<ChatEntry?> ReadEntry(CancellationToken cancellationToken);

/// <summary>
/// Prompts for a line in answer to a question put while a message is being dealt with; null when there is no more
/// input. Cancelled when the question no longer needs an answer.
/// </summary>
internal delegate Task<string?> ReadAnswer(CancellationToken cancellationToken);

/// <summary>
/// Lets the user pick one of the labels with the arrow keys, typing to narrow them down. Returns the index of the one
/// picked, or -1 when the user gave up. Only where there is a terminal to pick on.
/// </summary>
internal delegate Task<int> ChooseEntry(string title, IReadOnlyList<string> labels, CancellationToken cancellationToken);

internal static class ChatInput
{
    /// <summary>Input read line by line, for pipes, files and terminals whose output goes elsewhere.</summary>
    public static ReadEntry Lines(TextReader input, ChatScreen screen) => async cancellationToken =>
    {
        await screen.WriteAsync("> ", cancellationToken);
        var line = await input.ReadLineAsync(cancellationToken);
        if (line is null)
        {
            // Leaves the shell's prompt on a line of its own.
            await screen.LineAsync();
            return null;
        }

        return EndsInput(line) ? null : new ChatEntry(line);
    };

    /// <summary>Answers read as the next lines of the same input.</summary>
    public static ReadAnswer Answers(TextReader input, ChatScreen screen) => async cancellationToken =>
    {
        await screen.WriteAsync("? ", cancellationToken);
        // Some inputs hold up the thread that reads them, and the question may be settled meanwhile.
        var line = await Task.Run(() => input.ReadLineAsync(cancellationToken).AsTask(), cancellationToken)
            .WaitAsync(cancellationToken);
        return line is null || EndsInput(line) ? null : line;
    };

    // A Windows console hands over Ctrl+Z as a character rather than as the end of the input.
    private static bool EndsInput(string line) => line.StartsWith('\u001a');
}
