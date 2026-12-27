using System.Text.Json;

namespace Enkidu.Contracts;

/// <param name="Url">The address the web app is served at; null while it is off.</param>
/// <param name="Port">The loopback port what serves HTTPS forwards to.</param>
/// <param name="Devices">The devices that can sign in, oldest first.</param>
public sealed record WebState(string? Url, int? Port, IReadOnlyList<WebDeviceInfo> Devices);

/// <param name="Current">Whether this is the device that is asking.</param>
public sealed record WebDeviceInfo(string Name, DateTimeOffset AddedAt, DateTimeOffset LastUsedAt, bool Current = false);

/// <param name="Domain">The host name the browser will use.</param>
/// <param name="Port">The loopback port to listen on; the one set before, or the usual one, when null.</param>
public sealed record SetWebRequest(string? Domain, int? Port);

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
