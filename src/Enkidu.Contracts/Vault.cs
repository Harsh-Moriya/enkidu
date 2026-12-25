namespace Enkidu.Contracts;

/// <summary>A sign-in the user stored. Its password is never sent.</summary>
/// <param name="Name">What the entry is called.</param>
/// <param name="Site">The only address the password is for: scheme, host and port.</param>
/// <param name="Username">Who signs in.</param>
public sealed record VaultEntryInfo(string Name, string Site, string Username);

public sealed record VaultList(IReadOnlyList<VaultEntryInfo> Items);

/// <summary>The whole of an entry, so that the address a password is for cannot be changed without giving the password.</summary>
public sealed record SetVaultEntryRequest(string Site, string Username, string Password);
