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

/// <summary>A computer asks to be added with a passphrase in place of a passkey.</summary>
/// <param name="Code">The code <c>enkidu web pair</c> showed.</param>
/// <param name="Name">What the computer is to be called.</param>
public sealed record PassphrasePairRequest(string? Code, string? Name, string? Passphrase);

/// <summary>A computer's passphrase, to sign in or to confirm with.</summary>
public sealed record PassphraseRequest(string? Passphrase);

/// <param name="Name">The computer this browser signs in as with a passphrase; null when it was not added with one.</param>
public sealed record DeviceSignIn(string? Name);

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

/// <param name="PublicKey">The key the device's browser is to subscribe with.</param>
/// <param name="On">Whether this device is sent notifications.</param>
/// <param name="Details">Whether they say what is asked, or only that something is.</param>
public sealed record WebPushState(string PublicKey, bool On, bool Details);

/// <summary>What a browser gives for a subscription it made.</summary>
/// <param name="Endpoint">The address its push service takes messages at.</param>
/// <param name="P256dh">The browser's public key, in base64url.</param>
/// <param name="Auth">Its secret for the encryption, in base64url.</param>
/// <param name="Details">Whether notifications are to say what is asked.</param>
public sealed record SubscribePushRequest(string? Endpoint, string? P256dh, string? Auth, bool Details);

/// <summary>What a notification carries to the app, which shows it.</summary>
/// <param name="ConversationId">The chat that pressing it opens.</param>
/// <param name="ApprovalId">The call that its Yes and No answer; null when it has none.</param>
/// <param name="Tag">A later notification with the same one takes its place.</param>
public sealed record PushNotice(string Title, string Body, Guid? ConversationId, Guid? ApprovalId, string Tag);
