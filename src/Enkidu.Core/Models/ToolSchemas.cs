using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Enkidu.Core.Models;

/// <summary>Answers a call the claude program makes of a tool Enkidu offered it, with the text the program is to be given.</summary>
/// <param name="tool">The tool called.</param>
/// <param name="arguments">The arguments, as JSON text.</param>
/// <param name="cancellationToken">Ended when the program gives the call up.</param>
public delegate Task<string> ToolCallAnswer(string tool, string arguments, CancellationToken cancellationToken);

/// <summary>
/// The tools of the replies being made by the claude program, each offered to it under a token that only that reply knows.
/// The program is shown the tools' schemas so that the model can call them; Enkidu runs the calls itself, except where an
/// offer comes with an answer, as that of a job's permission questions does.
/// </summary>
public sealed class ToolSchemas
{
    /// <summary>Where the service serves the schemas.</summary>
    public const string EndpointPath = "/mcp";

    private readonly ConcurrentDictionary<string, (IReadOnlyList<ToolDefinition> Tools, ToolCallAnswer? Answer)> _offered = new();

    /// <summary>Offers the tools until the returned registration is disposed.</summary>
    /// <param name="tools">What the program is shown.</param>
    /// <param name="answer">Answers the program's calls of them; null leaves the calls to be refused, as Enkidu runs those itself.</param>
    public Registration Offer(IReadOnlyList<ToolDefinition> tools, ToolCallAnswer? answer = null)
    {
        var token = Base64Url(RandomNumberGenerator.GetBytes(32));
        _offered[Key(token)] = (tools, answer);
        return new Registration(token, () => _offered.TryRemove(Key(token), out _));
    }

    /// <summary>The tools offered under a token; null for a token no reply holds.</summary>
    public IReadOnlyList<ToolDefinition>? Find(string token) => _offered.TryGetValue(Key(token), out var offer) ? offer.Tools : null;

    /// <summary>What answers the calls of the tools offered under a token; null when nothing does.</summary>
    public ToolCallAnswer? FindAnswer(string token) => _offered.TryGetValue(Key(token), out var offer) ? offer.Answer : null;

    // Looked up by digest, so how long a lookup takes says nothing about the token.
    private static string Key(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public sealed class Registration(string token, Action end) : IDisposable
    {
        public string Token => token;

        public void Dispose() => end();
    }
}
