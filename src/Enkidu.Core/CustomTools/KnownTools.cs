using System.Collections;
using Enkidu.Core.Mcp;

namespace Enkidu.Core.CustomTools;

/// <summary>The names of the tools there are: Enkidu's own and the user's custom tools, as the folders are now.</summary>
/// <param name="builtIn">The names of Enkidu's own tools.</param>
public sealed class KnownTools(EnkiduPaths paths, IReadOnlyCollection<string> builtIn) : IReadOnlyCollection<string>
{
    // A custom tool counts wherever it is: an agent that names one of another space just never has it offered.
    // An MCP server counts as name__*, which is how an agent is given the tools of a server.
    private IReadOnlyList<string> Names =>
        [.. builtIn.Concat(CustomToolLibrary.Names(paths)).Concat(McpConfig.AgentNames(paths)).Distinct(StringComparer.Ordinal)];

    public int Count => Names.Count;

    public IEnumerator<string> GetEnumerator() => Names.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
