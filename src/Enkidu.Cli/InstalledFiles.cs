namespace Enkidu.Cli;

/// <summary>The files an installed Enkidu runs from, which its own chats are not to change.</summary>
public static class InstalledFiles
{
    /// <param name="program">The program that is running.</param>
    /// <param name="environment">Says where the user's units are kept.</param>
    /// <returns>The program, and the unit that starts it at login, whether or not that is there.</returns>
    public static IReadOnlyList<string> Of(string program, Func<string, string?> environment) =>
        [program, LinuxStartup.UnitPath(environment)];
}
