namespace Enkidu.Cli;

/// <summary>Something typed into a chat.</summary>
/// <param name="Text">What was typed, with its lines divided by line feeds.</param>
/// <param name="Interrupted">Cancelled if the user asks, while this is being dealt with, for it to stop.</param>
internal sealed record ChatEntry(string Text, CancellationToken Interrupted = default);

/// <summary>Reads what is typed next; null when the typing is over.</summary>
internal delegate Task<ChatEntry?> ReadEntry(CancellationToken cancellationToken);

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

        // A Windows console hands over Ctrl+Z as a character rather than as the end of the input.
        return line.StartsWith('\u001a') ? null : new ChatEntry(line);
    };
}
