using System.Buffers.Text;
using System.Security.Cryptography;
using Enkidu.Contracts;

namespace Enkidu.Api.Tests;

/// <summary>The keys a browser makes for a push subscription.</summary>
internal sealed class PushBrowser(string endpoint) : IDisposable
{
    private readonly ECDiffieHellman _key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
    private readonly byte[] _auth = RandomNumberGenerator.GetBytes(16);

    public SubscribePushRequest Subscription(bool details = true) =>
        new(endpoint, Base64Url.EncodeToString(PublicKey), Base64Url.EncodeToString(_auth), details);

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
