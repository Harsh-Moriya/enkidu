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

/// <param name="Id">The part's name in <see cref="GoogleSignInRequest"/> and <see cref="GoogleSwitches"/>.</param>
/// <param name="Title">What the user reads.</param>
/// <param name="On">Whether agents may use it.</param>
/// <param name="Granted">Whether the sign-in holds its rights, without which it cannot be switched on.</param>
/// <param name="Used">When it was last started for a chat or a task.</param>
public sealed record GoogleServiceInfo(string Id, string Title, bool On, bool Granted, DateTimeOffset? Used);

/// <param name="State">One of <see cref="SignInStates"/>.</param>
/// <param name="Who">The address signed in with.</param>
/// <param name="ClientId">The client the sign-in was made with, which is no secret.</param>
/// <param name="ReturnAddress">The address to give the client in Google's console; null while the web app is not set up.</param>
public sealed record GoogleAccountInfo(
    string State, string? Who, string? ClientId, string? ReturnAddress, IReadOnlyList<GoogleServiceInfo> Services);

/// <param name="ClientId">The client the user made; left out to sign in again with the one stored.</param>
/// <param name="ClientSecret">Its secret, which is stored and never given back.</param>
/// <param name="Services">The parts to sign in to, by <see cref="GoogleServiceInfo.Id"/>.</param>
public sealed record GoogleSignInRequest(string? ClientId, string? ClientSecret, IReadOnlyList<string> Services);

public sealed record GoogleSwitches(IReadOnlyList<string> Services);
