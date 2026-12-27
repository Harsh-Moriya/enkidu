using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Enkidu.Contracts;

namespace Enkidu.Api.Tests;

/// <summary>The keys a browser makes for a push subscription, which alone can read what is sent to it (RFC 8291).</summary>
internal sealed class PushBrowser(string endpoint) : IDisposable
{
    private readonly ECDiffieHellman _key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
    private readonly byte[] _auth = RandomNumberGenerator.GetBytes(16);

    public SubscribePushRequest Subscription(bool details = true) =>
        new(endpoint, Base64Url.EncodeToString(PublicKey), Base64Url.EncodeToString(_auth), details);

    /// <summary>The notification in a message sent to this browser.</summary>
    public PushNotice Read(byte[] message)
    {
        // Salt, record size, and the sender's key with its length, then one record (RFC 8188).
        var salt = message[..16];
        Assert.True(BinaryPrimitives.ReadUInt32BigEndian(message.AsSpan(16)) >= message.Length - 21 - message[20]);
        var sender = message[21..(21 + message[20])];
        var record = message[(21 + message[20])..];
        using var theirs = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = sender[1..33], Y = sender[33..] },
        });

        var shared = _key.DeriveRawSecretAgreement(theirs.PublicKey);
        byte[] info = [.. "WebPush: info\0"u8, .. PublicKey, .. sender];
        var input = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32, _auth, info);
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, input, 16, salt, "Content-Encoding: aes128gcm\0"u8.ToArray());
        var nonce = HKDF.DeriveKey(HashAlgorithmName.SHA256, input, 12, salt, "Content-Encoding: nonce\0"u8.ToArray());
        var plain = new byte[record.Length - 16];
        using var cipher = new AesGcm(key, tagSizeInBytes: 16);
        cipher.Decrypt(nonce, record.AsSpan(0, plain.Length), record.AsSpan(plain.Length), plain);
        // What follows the text is a mark for the last record and any padding.
        var end = plain.AsSpan().TrimEnd((byte)0).Length - 1;
        return JsonSerializer.Deserialize(Encoding.UTF8.GetString(plain, 0, end), ContractsJsonContext.Default.PushNotice)!;
    }

    private byte[] PublicKey
    {
        get
        {
            var point = _key.ExportParameters(includePrivateParameters: false).Q;
            return [4, .. point.X!, .. point.Y!];
        }
    }

    public void Dispose() => _key.Dispose();
}
