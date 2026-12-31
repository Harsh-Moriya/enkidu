using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Enkidu.Core.Backup;

/// <summary>
/// The code of a move file, and the sealing of the keys in it: AES-256-GCM under a key derived from the code. The code is
/// made here and shown once, so that no weak one can be chosen, and is kept nowhere.
/// </summary>
public static class MoveCode
{
    // The thirty-two of Crockford: no I, L, O or U to be taken for something else.
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    private const int Iterations = 600_000;

    private const int SaltBytes = 16;

    private const int NonceBytes = 12;

    private const int TagBytes = 16;

    /// <summary>Sixteen characters, eighty random bits, in fours.</summary>
    public static string New() => string.Join('-', RandomNumberGenerator.GetString(Alphabet, 16).Chunk(4).Select(four => new string(four)));

    /// <returns>The salt, the nonce, the tag and what was encrypted, one after the other.</returns>
    internal static byte[] Seal(string code, IReadOnlyDictionary<string, string> files)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(files);
        var sealedBytes = new byte[SaltBytes + NonceBytes + TagBytes + plain.Length];
        var parts = sealedBytes.AsSpan();
        RandomNumberGenerator.Fill(parts[..(SaltBytes + NonceBytes)]);
        using var cipher = new AesGcm(Key(code, parts[..SaltBytes]), TagBytes);
        cipher.Encrypt(
            parts.Slice(SaltBytes, NonceBytes), plain, parts[(SaltBytes + NonceBytes + TagBytes)..], parts.Slice(SaltBytes + NonceBytes, TagBytes));
        return sealedBytes;
    }

    /// <exception cref="InvalidDataException">The code does not open it.</exception>
    internal static Dictionary<string, string> Open(string code, ReadOnlySpan<byte> sealedBytes)
    {
        const string Refusal = "That code does not open the keys in this file. Nothing was changed.";
        if (sealedBytes.Length < SaltBytes + NonceBytes + TagBytes)
        {
            throw new InvalidDataException(Refusal);
        }

        var plain = new byte[sealedBytes.Length - SaltBytes - NonceBytes - TagBytes];
        try
        {
            using var cipher = new AesGcm(Key(code, sealedBytes[..SaltBytes]), TagBytes);
            cipher.Decrypt(
                sealedBytes.Slice(SaltBytes, NonceBytes), sealedBytes[(SaltBytes + NonceBytes + TagBytes)..],
                sealedBytes.Slice(SaltBytes + NonceBytes, TagBytes), plain);
        }
        catch (AuthenticationTagMismatchException)
        {
            throw new InvalidDataException(Refusal);
        }

        return JsonSerializer.Deserialize<Dictionary<string, string>>(plain)!;
    }

    // Read as a person may type it: in any case, with or without the dashes, and with the letters that are not used for the figures they look like.
    private static byte[] Key(string code, ReadOnlySpan<byte> salt)
    {
        var typed = new StringBuilder(code.ToUpperInvariant())
            .Replace("-", "").Replace(" ", "").Replace('O', '0').Replace('I', '1').Replace('L', '1').ToString();
        return Rfc2898DeriveBytes.Pbkdf2(typed, salt, Iterations, HashAlgorithmName.SHA256, 32);
    }
}
