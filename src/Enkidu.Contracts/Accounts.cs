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

/// <param name="Id">The part's name in a sign-in request and in <see cref="AccountSwitches"/>.</param>
/// <param name="Title">What the user reads.</param>
/// <param name="On">Whether agents may use it.</param>
/// <param name="Granted">Whether the sign-in holds its rights, without which it cannot be switched on.</param>
/// <param name="Used">When it was last started for a chat or a task.</param>
public sealed record AccountServiceInfo(string Id, string Title, bool On, bool Granted, DateTimeOffset? Used);

/// <param name="State">One of <see cref="SignInStates"/>.</param>
/// <param name="Who">The address signed in with.</param>
/// <param name="ClientId">The client the sign-in was made with, which is no secret.</param>
/// <param name="ReturnAddress">The address to give the client in Google's console; null while the web app is not set up.</param>
public sealed record GoogleAccountInfo(
    string State, string? Who, string? ClientId, string? ReturnAddress, IReadOnlyList<AccountServiceInfo> Services);

/// <param name="ClientId">The client the user made; left out to sign in again with the one stored.</param>
/// <param name="ClientSecret">Its secret, which is stored and never given back.</param>
/// <param name="Services">The parts to sign in to, by <see cref="AccountServiceInfo.Id"/>.</param>
public sealed record GoogleSignInRequest(string? ClientId, string? ClientSecret, IReadOnlyList<string> Services);

/// <param name="Code">The code to type on Microsoft's page.</param>
/// <param name="Url">That page.</param>
/// <param name="Until">When the code runs out.</param>
public sealed record MicrosoftCode(string Code, string Url, DateTimeOffset Until);

/// <param name="State">One of <see cref="SignInStates"/>.</param>
/// <param name="Who">The address signed in with.</param>
/// <param name="ClientId">The application the sign-in was made with, which is no secret.</param>
/// <param name="Waiting">The code of a sign-in that waits for the user; null when none does.</param>
/// <param name="Failed">Why the last sign-in did not complete.</param>
public sealed record MicrosoftAccountInfo(
    string State, string? Who, string? ClientId, MicrosoftCode? Waiting, string? Failed, IReadOnlyList<AccountServiceInfo> Services);

/// <param name="ClientId">The ID of the application the user registered; left out to sign in again with the one stored.</param>
/// <param name="Services">The parts to sign in to, by <see cref="AccountServiceInfo.Id"/>.</param>
public sealed record MicrosoftSignInRequest(string? ClientId, IReadOnlyList<string> Services);

/// <param name="Services">The parts of an account that agents may use, by <see cref="AccountServiceInfo.Id"/>.</param>
public sealed record AccountSwitches(IReadOnlyList<string> Services);
