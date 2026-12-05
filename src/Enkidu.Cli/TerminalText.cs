namespace Enkidu.Cli;

internal static class TerminalText
{
    /// <summary>Text from a model or a provider, without the characters that could take over a terminal.</summary>
    // Every escape sequence starts with a control character, and without it the rest is only visible text.
    // Dropping characters one at a time also works when a sequence is split between two pieces of a reply.
    public static string Clean(string text) => string.Concat(text.Where(c => !char.IsControl(c) || c is '\n' or '\t'));
}
