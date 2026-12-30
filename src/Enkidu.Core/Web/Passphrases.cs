using System.Security.Cryptography;

namespace Enkidu.Core;

/// <summary>
/// The passphrases of the computers that sign in with one: how they are kept, and how many wrong ones are taken. A
/// passphrase can be guessed where a passkey cannot, so the hash is slow and a device is stopped for a while.
/// </summary>
public sealed class Passphrases(TimeProvider time)
{
    public const int Shortest = 12;

    public const int Longest = 200;

    private const int Tries = 5;

    private const int Rounds = 210_000;

    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(15);

    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, (int Count, DateTimeOffset Last)> _wrong = [];

    /// <summary>What is wrong with a passphrase someone wants; null when it can be used.</summary>
    public static string? Problem(string? passphrase) =>
        string.IsNullOrWhiteSpace(passphrase) || passphrase.Length is < Shortest or > Longest
            ? $"A passphrase has {Shortest} to {Longest} characters. A few words are easy to type and hard to guess."
            : null;

    public static string Hash(string passphrase)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        return $"pbkdf2-sha512${Rounds}${Convert.ToBase64String(salt)}${Convert.ToBase64String(Derive(passphrase, salt, Rounds))}";
    }

    /// <summary>Whether this is the passphrase of the hash; null when the device has to wait before it is tried again.</summary>
    public bool? Check(Guid device, string hash, string? typed)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            var (count, last) = _wrong.GetValueOrDefault(device);
            count = now - last >= Pause ? 0 : count;
            if (count >= Tries)
            {
                return null;
            }

            // Counted before it is checked, so that many sent at once do not each find the count where it was.
            _wrong[device] = (count + 1, now);
        }

        var parts = hash.Split('$');
        var right = typed is { Length: <= Longest }
            && CryptographicOperations.FixedTimeEquals(
                Derive(typed, Convert.FromBase64String(parts[2]), int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture)),
                Convert.FromBase64String(parts[3]));
        if (right)
        {
            lock (_lock)
            {
                _wrong.Remove(device);
            }
        }

        return right;
    }

    private static byte[] Derive(string passphrase, byte[] salt, int rounds) =>
        Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, rounds, HashAlgorithmName.SHA512, 64);
}
