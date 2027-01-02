namespace Enkidu.Cli;

/// <summary>What an installed Enkidu runs from, which its own chats are not to change.</summary>
public static class InstalledFiles
{
    /// <param name="program">The program that is running.</param>
    /// <param name="extensions">The folder whose libraries the program loads.</param>
    /// <param name="environment">Says where the user's units are kept.</param>
    /// <returns>The program, the unit that starts it at login, whether or not that is there, and the extensions folder.</returns>
    public static IReadOnlyList<string> Of(string program, string extensions, Func<string, string?> environment) =>
        [program, LinuxStartup.UnitPath(environment), extensions];
}
