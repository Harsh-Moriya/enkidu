using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Enkidu.Core.Storage;
using Microsoft.Data.Sqlite;

namespace Enkidu.Core;

/// <summary>A device that can sign in to the web app.</summary>
public sealed record WebDevice(Guid Id, string Name, DateTimeOffset AddedAt, DateTimeOffset LastUsedAt);

/// <summary>What is kept of a passkey to check a sign-in with it: nothing that could be used to sign in.</summary>
public sealed record WebPasskey(
    byte[] CredentialId,
    byte[] PublicKey,
    uint SignCount,
    string[]? Transports,
    bool IsUserVerified,
    bool IsBackupEligible,
    bool IsBackedUp,
    byte[] AttestationObject,
    byte[] ClientDataJson,
    DateTimeOffset CreatedAt);

/// <summary>A device that signs in with a passphrase.</summary>
/// <param name="Hash">The passphrase's, to check what is typed against.</param>
public sealed record WebPassphraseDevice(Guid DeviceId, string Name, string Hash);

/// <param name="DeviceId">The device that is signed in.</param>
/// <param name="Extended">Whether this use moved the end of the session, so that the cookie has to be sent again.</param>
public sealed record WebSession(Guid DeviceId, bool Extended);

/// <summary>Where a device's notifications go, as its browser gave it.</summary>
/// <param name="Details">Whether a notification says what is asked, or only that something is.</param>
/// <param name="AddedAt">When the device first asked for them.</param>
public sealed record WebSubscription(Guid DeviceId, string Endpoint, string P256dh, string Auth, bool Details, DateTimeOffset AddedAt);

/// <summary>The devices of the web app and who of them is signed in.</summary>
public sealed class WebStore(Database database, TimeProvider time)
{
    /// <summary>How long a session lasts after its last use.</summary>
    public static readonly TimeSpan SessionLife = TimeSpan.FromDays(30);

    // A use within this time of the last one noted is not written down, so that a page loading does not write for every request.
    private static readonly TimeSpan Noted = TimeSpan.FromHours(1);

    private const string DeviceColumns = "id, name, added_at, last_used_at";

    private const string SubscriptionColumns = "passkey_id, endpoint, p256dh, auth, details, added_at";

    private const string PasskeyColumns =
        "credential_id, public_key, sign_count, transports, user_verified, backup_eligible, backed_up, attestation_object, client_data_json, added_at";

    /// <summary>The devices, oldest first.</summary>
    public IReadOnlyList<WebDevice> Devices()
    {
        using var connection = database.Open();
        return [.. connection.Query<DeviceRow>($"SELECT {DeviceColumns} FROM web_passkeys ORDER BY added_at, name").Select(Device)];
    }

    public IReadOnlyList<WebPasskey> Passkeys()
    {
        using var connection = database.Open();
        return [.. connection.Query<PasskeyRow>($"SELECT {PasskeyColumns} FROM web_passkeys WHERE credential_id IS NOT NULL ORDER BY added_at").Select(Passkey)];
    }

    public WebPasskey? FindPasskey(byte[] credentialId)
    {
        using var connection = database.Open();
        var row = connection.QuerySingleOrDefault<PasskeyRow>(
            $"SELECT {PasskeyColumns} FROM web_passkeys WHERE credential_id = @credentialId", new { credentialId });
        return row is null ? null : Passkey(row);
    }

    /// <summary>The passkey of a device; null when it has none or there is no device of the id.</summary>
    public WebPasskey? PasskeyOf(Guid deviceId)
    {
        using var connection = database.Open();
        var row = connection.QuerySingleOrDefault<PasskeyRow>($"SELECT {PasskeyColumns} FROM web_passkeys WHERE id = @deviceId AND credential_id IS NOT NULL", new { deviceId });
        return row is null ? null : Passkey(row);
    }

    public WebDevice? DeviceOf(byte[] credentialId)
    {
        using var connection = database.Open();
        var row = connection.QuerySingleOrDefault<DeviceRow>(
            $"SELECT {DeviceColumns} FROM web_passkeys WHERE credential_id = @credentialId", new { credentialId });
        return row is null ? null : Device(row);
    }

    /// <summary>Adds a device with its passkey. A name another one has is given a number.</summary>
    public WebDevice Add(string name, WebPasskey passkey) => Insert(name, passkey);

    /// <summary>Adds a device that signs in with a passphrase. A name another one has is given a number.</summary>
    /// <returns>With the device, the key its browser is to keep, which is not kept here.</returns>
    public (WebDevice Device, string Key) AddWithPassphrase(string name, string passphraseHash)
    {
        var key = NewToken();
        return (Insert(name, passkey: null, passphraseHash, Hash(key)), key);
    }

    /// <summary>The device whose browser keeps this key; null when there is none.</summary>
    public WebPassphraseDevice? DeviceWithKey(string key)
    {
        using var connection = database.Open();
        var row = connection.QuerySingleOrDefault<PassphraseRow>(
            "SELECT id, name, passphrase_hash FROM web_passkeys WHERE device_key_hash = @hash", new { hash = Hash(key) });
        return row is null ? null : new WebPassphraseDevice(Guid.Parse(row.Id), row.Name, row.PassphraseHash);
    }

    /// <summary>The hash of a device's passphrase; null when it has a passkey or there is no device of the id.</summary>
    public string? PassphraseOf(Guid deviceId)
    {
        using var connection = database.Open();
        return connection.QuerySingleOrDefault<string?>("SELECT passphrase_hash FROM web_passkeys WHERE id = @deviceId", new { deviceId });
    }

    // A device has one way of signing in, and the columns of the other are left empty.
    private WebDevice Insert(string name, WebPasskey? passkey, string? passphraseHash = null, byte[]? deviceKeyHash = null)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        var kept = name;
        for (var copy = 2; Taken(connection, transaction, kept); copy++)
        {
            kept = $"{name} {copy}";
        }

        var device = new WebDevice(Guid.CreateVersion7(), kept, time.GetUtcNow(), time.GetUtcNow());
        connection.Execute(
            """
            INSERT INTO web_passkeys (id, name, credential_id, public_key, sign_count, transports, user_verified, backup_eligible,
              backed_up, attestation_object, client_data_json, passphrase_hash, device_key_hash, added_at, last_used_at)
            VALUES (@Id, @Name, @CredentialId, @PublicKey, @SignCount, @Transports, @IsUserVerified, @IsBackupEligible,
              @IsBackedUp, @AttestationObject, @ClientDataJson, @passphraseHash, @deviceKeyHash, @AddedAt, @LastUsedAt)
            """,
            new
            {
                device.Id,
                device.Name,
                passkey?.CredentialId,
                passkey?.PublicKey,
                SignCount = (long?)passkey?.SignCount,
                Transports = passkey?.Transports is { } transports ? JsonSerializer.Serialize(transports) : null,
                passkey?.IsUserVerified,
                passkey?.IsBackupEligible,
                passkey?.IsBackedUp,
                passkey?.AttestationObject,
                passkey?.ClientDataJson,
                passphraseHash,
                deviceKeyHash,
                device.AddedAt,
                device.LastUsedAt,
            },
            transaction);
        transaction.Commit();
        return device;
    }

    /// <summary>Keeps what a sign-in changes in a passkey: its counter, and whether it is backed up.</summary>
    public void SignedIn(byte[] credentialId, uint signCount, bool backedUp)
    {
        using var connection = database.Open();
        connection.Execute(
            "UPDATE web_passkeys SET sign_count = @signCount, backed_up = @backedUp, last_used_at = @now WHERE credential_id = @credentialId",
            new { credentialId, signCount = (long)signCount, backedUp, now = time.GetUtcNow() });
    }

    /// <summary>Removes the device with this name or id, and ends its sessions.</summary>
    /// <returns>The device removed; null when there is none.</returns>
    public WebDevice? Remove(string nameOrId)
    {
        using var connection = database.Open();
        var row = connection.QuerySingleOrDefault<DeviceRow>(
            $"DELETE FROM web_passkeys WHERE name = @nameOrId OR id = @nameOrId RETURNING {DeviceColumns}", new { nameOrId });
        return row is null ? null : Device(row);
    }

    /// <summary>Signs a device in.</summary>
    /// <returns>The value for its cookie, which is not kept.</returns>
    public string StartSession(Guid deviceId)
    {
        var token = NewToken();
        using var connection = database.Open();
        // Sessions nobody came back to are cleared out as new ones are made.
        connection.Execute("DELETE FROM web_sessions WHERE last_used_at <= @ended", new { ended = time.GetUtcNow() - SessionLife });
        connection.Execute(
            "INSERT INTO web_sessions (token_hash, passkey_id, created_at, last_used_at) VALUES (@hash, @deviceId, @now, @now)",
            new { hash = Hash(token), deviceId, now = time.GetUtcNow() });
        return token;
    }

    /// <summary>The session of the value in a cookie, moving its end on; null when there is none or it ran out.</summary>
    public WebSession? UseSession(string token)
    {
        var hash = Hash(token);
        var now = time.GetUtcNow();
        using var connection = database.Open();
        var row = connection.QuerySingleOrDefault<SessionRow>(
            "SELECT passkey_id, last_used_at FROM web_sessions WHERE token_hash = @hash", new { hash });
        if (row is null || now - row.LastUsedAt >= SessionLife)
        {
            return null;
        }

        var deviceId = Guid.Parse(row.PasskeyId);
        if (now - row.LastUsedAt < Noted)
        {
            return new WebSession(deviceId, Extended: false);
        }

        connection.Execute("UPDATE web_sessions SET last_used_at = @now WHERE token_hash = @hash", new { hash, now });
        connection.Execute("UPDATE web_passkeys SET last_used_at = @now WHERE id = @deviceId", new { deviceId, now });
        return new WebSession(deviceId, Extended: true);
    }

    /// <summary>Signs a device out, which also ends its notifications.</summary>
    /// <returns>The device signed out; null when the value was of no session.</returns>
    public Guid? EndSession(string token)
    {
        using var connection = database.Open();
        var deviceId = connection.QuerySingleOrDefault<string>(
            """
            DELETE FROM push_subscriptions WHERE passkey_id IN (SELECT passkey_id FROM web_sessions WHERE token_hash = @hash);
            DELETE FROM web_sessions WHERE token_hash = @hash RETURNING passkey_id;
            """,
            new { hash = Hash(token) });
        return deviceId is null ? null : Guid.Parse(deviceId);
    }

    /// <summary>Keeps where a device's notifications go, in place of what it gave before.</summary>
    public void Subscribe(Guid deviceId, string endpoint, string p256dh, string auth, bool details)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        // A browser that was paired again keeps its address, and is one device to send to.
        connection.Execute(
            "DELETE FROM push_subscriptions WHERE endpoint = @endpoint AND passkey_id <> @deviceId",
            new { endpoint, deviceId },
            transaction);
        connection.Execute(
            """
            INSERT INTO push_subscriptions (passkey_id, endpoint, p256dh, auth, details, added_at)
            VALUES (@deviceId, @endpoint, @p256dh, @auth, @details, @now)
            ON CONFLICT (passkey_id) DO UPDATE SET
              endpoint = excluded.endpoint, p256dh = excluded.p256dh, auth = excluded.auth, details = excluded.details
            """,
            new { deviceId, endpoint, p256dh, auth, details, now = time.GetUtcNow() },
            transaction);
        transaction.Commit();
    }

    public void Unsubscribe(Guid deviceId)
    {
        using var connection = database.Open();
        connection.Execute("DELETE FROM push_subscriptions WHERE passkey_id = @deviceId", new { deviceId });
    }

    /// <summary>Removes a subscription its push service says is gone, unless the device has given another since.</summary>
    public void Gone(Guid deviceId, string endpoint)
    {
        using var connection = database.Open();
        connection.Execute(
            "DELETE FROM push_subscriptions WHERE passkey_id = @deviceId AND endpoint = @endpoint", new { deviceId, endpoint });
    }

    public WebSubscription? SubscriptionOf(Guid deviceId)
    {
        using var connection = database.Open();
        var row = connection.QuerySingleOrDefault<SubscriptionRow>(
            $"SELECT {SubscriptionColumns} FROM push_subscriptions WHERE passkey_id = @deviceId", new { deviceId });
        return row is null ? null : Subscription(row);
    }

    /// <summary>Whether any device is signed in now.</summary>
    public bool AnySignedIn()
    {
        using var connection = database.Open();
        return connection.ExecuteScalar<bool>(
            "SELECT EXISTS (SELECT 1 FROM web_sessions WHERE last_used_at > @ended)", new { ended = time.GetUtcNow() - SessionLife });
    }

    /// <summary>The subscriptions of the devices that are still signed in.</summary>
    public IReadOnlyList<WebSubscription> Subscribers()
    {
        using var connection = database.Open();
        return
        [
            .. connection.Query<SubscriptionRow>(
                $"""
                SELECT {SubscriptionColumns} FROM push_subscriptions AS subscription
                WHERE EXISTS (SELECT 1 FROM web_sessions AS session
                              WHERE session.passkey_id = subscription.passkey_id AND session.last_used_at > @ended)
                """,
                new { ended = time.GetUtcNow() - SessionLife }).Select(Subscription),
        ];
    }

    private static WebSubscription Subscription(SubscriptionRow row) =>
        new(Guid.Parse(row.PasskeyId), row.Endpoint, row.P256dh, row.Auth, row.Details, row.AddedAt);

    private static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // The value is long and random, so one hash without salt is enough to make a copy of the database useless for signing in.
    private static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    private static bool Taken(SqliteConnection connection, SqliteTransaction transaction, string name) =>
        connection.ExecuteScalar<bool>("SELECT EXISTS (SELECT 1 FROM web_passkeys WHERE name = @name)", new { name }, transaction);

    private static WebDevice Device(DeviceRow row) => new(Guid.Parse(row.Id), row.Name, row.AddedAt, row.LastUsedAt);

    private static WebPasskey Passkey(PasskeyRow row) => new(
        row.CredentialId,
        row.PublicKey,
        (uint)row.SignCount,
        row.Transports is null ? null : JsonSerializer.Deserialize<string[]>(row.Transports),
        row.UserVerified,
        row.BackupEligible,
        row.BackedUp,
        row.AttestationObject,
        row.ClientDataJson,
        row.AddedAt);

    private sealed class DeviceRow
    {
        public string Id { get; set; } = "";

        public string Name { get; set; } = "";

        public DateTimeOffset AddedAt { get; set; }

        public DateTimeOffset LastUsedAt { get; set; }
    }

    private sealed class PasskeyRow
    {
        public byte[] CredentialId { get; set; } = [];

        public byte[] PublicKey { get; set; } = [];

        public long SignCount { get; set; }

        public string? Transports { get; set; }

        public bool UserVerified { get; set; }

        public bool BackupEligible { get; set; }

        public bool BackedUp { get; set; }

        public byte[] AttestationObject { get; set; } = [];

        public byte[] ClientDataJson { get; set; } = [];

        public DateTimeOffset AddedAt { get; set; }
    }

    private sealed class PassphraseRow
    {
        public string Id { get; set; } = "";

        public string Name { get; set; } = "";

        public string PassphraseHash { get; set; } = "";
    }

    private sealed class SubscriptionRow
    {
        public string PasskeyId { get; set; } = "";

        public string Endpoint { get; set; } = "";

        public string P256dh { get; set; } = "";

        public string Auth { get; set; } = "";

        public bool Details { get; set; }

        public DateTimeOffset AddedAt { get; set; }
    }

    private sealed class SessionRow
    {
        public string PasskeyId { get; set; } = "";

        public DateTimeOffset LastUsedAt { get; set; }
    }
}
