using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Enkidu.Api.Tests;

/// <summary>A passkey that answers as a phone's browser would, for one site.</summary>
internal sealed class SoftAuthenticator(string domain, string origin) : IDisposable
{
    // Present and verified, and with attested data when the passkey is made.
    private const byte Made = 0x45;
    private const byte Used = 0x05;

    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly byte[] _credentialId = RandomNumberGenerator.GetBytes(32);
    private uint _count;

    public string Origin { get; set; } = origin;

    public string Create(JsonElement options)
    {
        var point = _key.ExportParameters(includePrivateParameters: false).Q;
        // The public key in COSE form: { 1: 2, 3: -7, -1: 1, -2: x, -3: y }.
        byte[] publicKey = [0xA5, 0x01, 0x02, 0x03, 0x26, 0x20, 0x01, 0x21, 0x58, 32, .. point.X!, 0x22, 0x58, 32, .. point.Y!];
        var data = AuthenticatorData(Made, [.. new byte[16], 0, (byte)_credentialId.Length, .. _credentialId, .. publicKey]);
        // { "fmt": "none", "attStmt": {}, "authData": bytes }
        byte[] attestation = [0xA3, 0x63, .. "fmt"u8, 0x64, .. "none"u8, 0x67, .. "attStmt"u8, 0xA0, 0x68, .. "authData"u8, 0x58, (byte)data.Length, .. data];
        return Credential(new { clientDataJSON = Encode(ClientData("webauthn.create", options)), attestationObject = Encode(attestation), transports = new[] { "internal" } });
    }

    public string Get(JsonElement options)
    {
        var client = ClientData("webauthn.get", options);
        var data = AuthenticatorData(Used, []);
        var signature = _key.SignData([.. data, .. SHA256.HashData(client)], HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        return Credential(new
        {
            clientDataJSON = Encode(client),
            authenticatorData = Encode(data),
            signature = Encode(signature),
            userHandle = Encode(Encoding.UTF8.GetBytes("owner")),
        });
    }

    public void Dispose() => _key.Dispose();

    private byte[] ClientData(string type, JsonElement options) => JsonSerializer.SerializeToUtf8Bytes(
        new { type, challenge = options.GetProperty("challenge").GetString(), origin = Origin, crossOrigin = false });

    private byte[] AuthenticatorData(byte flags, byte[] attested)
    {
        var count = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(count, _count++);
        return [.. SHA256.HashData(Encoding.UTF8.GetBytes(domain)), flags, .. count, .. attested];
    }

    private string Credential(object response) => JsonSerializer.Serialize(
        new { id = Encode(_credentialId), rawId = Encode(_credentialId), type = "public-key", clientExtensionResults = new { }, response });

    private static string Encode(byte[] bytes) => Base64Url.EncodeToString(bytes);
}
