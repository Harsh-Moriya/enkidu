namespace Enkidu.Contracts;

/// <summary>Whether a server at an address is signed in to.</summary>
public static class SignInStates
{
    public const string None = "none";

    public const string Connected = "connected";

    /// <summary>It was, and the other service no longer takes the sign-in.</summary>
    public const string Ended = "ended";
}

/// <param name="Name">The server's name.</param>
/// <param name="Space">The space it works in; null for one that works everywhere.</param>
/// <param name="Address">The host it is at.</param>
/// <param name="State">One of <see cref="SignInStates"/>.</param>
public sealed record AccountInfo(string Name, string? Space, string Address, string State);

public sealed record AccountList(IReadOnlyList<AccountInfo> Items);

/// <param name="Url">The other service's page, to be opened in a browser.</param>
public sealed record SignInStarted(string Url);
