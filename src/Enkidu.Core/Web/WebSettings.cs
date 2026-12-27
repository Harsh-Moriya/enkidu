namespace Enkidu.Core;

/// <summary>Where the web app is served.</summary>
/// <param name="Domain">The host name the browser uses, which passkeys are bound to; <c>localhost</c> to use it on this computer.</param>
/// <param name="Port">The loopback port the app's listener is on, which what serves HTTPS forwards to.</param>
public sealed record WebSettings(string Domain, int Port)
{
    public const int DefaultPort = 47319;

    /// <summary>
    /// Whether a passkey can be bound to this: a name with a dot, or <c>localhost</c>. An address, a scheme or a port cannot.
    /// </summary>
    public static bool IsDomain(string domain) =>
        domain == "localhost"
        || (domain.Contains('.', StringComparison.Ordinal) && !domain.EndsWith('.') && Uri.CheckHostName(domain) == UriHostNameType.Dns);
}
