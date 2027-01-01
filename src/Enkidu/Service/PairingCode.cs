using System.Security.Cryptography;
using System.Text;
using Enkidu.Contracts;

namespace Enkidu.Service;

/// <summary>The code that pairs a chat with a bot, when one is open. Not safe for use from two threads at once.</summary>
internal sealed class PairingCode(TimeProvider time)
{
    private const int Attempts = 5;

    private static readonly TimeSpan Life = TimeSpan.FromMinutes(10);

    private (string Code, DateTimeOffset Expires, int Failures)? _open;

    public TelegramPairing? Open => _open is { } open && open.Expires > time.GetUtcNow() ? new(open.Code, open.Expires) : null;

    /// <summary>Makes a code, replacing any that is open.</summary>
    public void Make() => _open = (RandomNumberGenerator.GetInt32(1_000_000).ToString("D6"), time.GetUtcNow() + Life, 0);

    public void Withdraw() => _open = null;

    /// <summary>Whether the text is the open code, which is then used up.</summary>
    public bool Take(string given)
    {
        if (_open is not { } open || open.Expires <= time.GetUtcNow())
        {
            _open = null;
            return false;
        }

        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(open.Code)))
        {
            // Six digits are few, so a code that is guessed at is withdrawn.
            _open = open.Failures + 1 >= Attempts ? null : open with { Failures = open.Failures + 1 };
            return false;
        }

        _open = null;
        return true;
    }
}
