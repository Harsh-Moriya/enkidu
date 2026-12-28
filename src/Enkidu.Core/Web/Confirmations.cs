using System.Collections.Concurrent;

namespace Enkidu.Core;

/// <summary>
/// The sessions of the web app whose device used its passkey a short while ago, which what is risky asks for. Held in memory,
/// so that after a restart it is asked for again.
/// </summary>
public sealed class Confirmations(TimeProvider time)
{
    public static readonly TimeSpan Life = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _ends = new();

    public void Add(string session) => _ends[session] = time.GetUtcNow() + Life;

    public bool Holds(string session) => _ends.TryGetValue(session, out var ends) && time.GetUtcNow() < ends;
}
