using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Enkidu.Core.Models;

/// <summary>
/// The tools of the replies being made by the claude program, each offered to it under a token that only that reply knows.
/// The program is shown the tools' schemas so that the model can call them; Enkidu runs the calls itself.
/// </summary>
public sealed class ToolSchemas
{
    /// <summary>Where the service serves the schemas.</summary>
    public const string EndpointPath = "/mcp";

    private readonly ConcurrentDictionary<string, IReadOnlyList<ToolDefinition>> _offered = new();

    /// <summary>Offers the tools until the returned registration is disposed.</summary>
    public Registration Offer(IReadOnlyList<ToolDefinition> tools)
    {
        var token = Base64Url(RandomNumberGenerator.GetBytes(32));
        _offered[Key(token)] = tools;
        return new Registration(token, () => _offered.TryRemove(Key(token), out _));
    }

    /// <summary>The tools offered under a token; null for a token no reply holds.</summary>
    public IReadOnlyList<ToolDefinition>? Find(string token) => _offered.GetValueOrDefault(Key(token));

    // Looked up by digest, so how long a lookup takes says nothing about the token.
    private static string Key(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public sealed class Registration(string token, Action end) : IDisposable
    {
        public string Token => token;

        public void Dispose() => end();
    }
}
