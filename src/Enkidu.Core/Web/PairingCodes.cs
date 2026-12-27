using System.Security.Cryptography;
using System.Text;

namespace Enkidu.Core;

/// <summary>
/// The code that lets a new device add its passkey. There is one at a time, held in memory: it works once, for ten minutes,
/// and five wrong guesses end it.
/// </summary>
public sealed class PairingCodes(TimeProvider time)
{
    public static readonly TimeSpan Life = TimeSpan.FromMinutes(10);

    private const int Guesses = 5;

    private const int Length = 8;

    // No I, O, 0 or 1, which are read for one another.
    private const string Letters = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    private readonly Lock _gate = new();
    private (byte[] Code, DateTimeOffset Ends, int Wrong)? _current;

    /// <summary>Makes a code, which replaces any that was valid.</summary>
    /// <returns>The code as it is shown, in two groups of four, and when it stops working.</returns>
    public (string Code, DateTimeOffset ExpiresAt) Make()
    {
        var code = RandomNumberGenerator.GetString(Letters, Length);
        var ends = time.GetUtcNow() + Life;
        lock (_gate)
        {
            _current = (Encoding.ASCII.GetBytes(code), ends, 0);
        }

        return ($"{code[..4]}-{code[4..]}", ends);
    }

    /// <summary>Whether this is the code. A wrong one counts against it.</summary>
    public bool IsValid(string? typed)
    {
        lock (_gate)
        {
            return Matches(typed);
        }
    }

    /// <summary>Uses the code up, if this is it.</summary>
    public bool Take(string? typed)
    {
        lock (_gate)
        {
            if (!Matches(typed))
            {
                return false;
            }

            _current = null;
            return true;
        }
    }

    private bool Matches(string? typed)
    {
        if (_current is not { } current || time.GetUtcNow() >= current.Ends)
        {
            return false;
        }

        // Typed by hand: the case, the dash and spaces do not count.
        var given = Encoding.UTF8.GetBytes(new string([.. (typed ?? "").Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant)]));
        if (CryptographicOperations.FixedTimeEquals(given, current.Code))
        {
            return true;
        }

        _current = current.Wrong + 1 >= Guesses ? null : current with { Wrong = current.Wrong + 1 };
        return false;
    }
}
