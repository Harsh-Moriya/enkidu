using System.Text.Json;

namespace Enkidu.Contracts;

/// <summary>A new device asks to add its passkey.</summary>
/// <param name="Code">The code <c>enkidu web pair</c> showed.</param>
/// <param name="Name">What the device is to be called.</param>
public sealed record PairRequest(string? Code, string? Name);

/// <param name="Ceremony">Names this attempt in the request that finishes it.</param>
/// <param name="Options">What the browser is given to make or use a passkey.</param>
public sealed record PasskeyChallenge(string Ceremony, JsonElement Options);

/// <param name="Ceremony">The attempt this finishes.</param>
/// <param name="Credential">What the browser answered with.</param>
public sealed record PasskeyAnswer(string? Ceremony, JsonElement Credential);

/// <param name="Code">The code to type on the new device.</param>
/// <param name="ExpiresAt">When the code stops working.</param>
/// <param name="Url">The address to open on it.</param>
public sealed record WebPairingCode(string Code, DateTimeOffset ExpiresAt, string Url);
