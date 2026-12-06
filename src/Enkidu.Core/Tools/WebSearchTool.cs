using System.Text;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tools;

/// <summary>The tool <c>web_search</c>: the pages a search of the web finds, with the part of each that matched.</summary>
public static class WebSearchTool
{
    private const int DefaultResults = 5;

    private const int MostResults = 10;

    private const int LongestQuery = 400;

    private const int LongestExcerpt = 1500;

    private static readonly ToolDefinition Definition = new(
        "web_search",
        "Searches the web and returns the title, address and an excerpt of each page found. Use web_fetch to read "
        + "a page whole. The query is sent to a search service, so leave out anything private.",
        JsonElement.Parse(
            $$"""
            {
              "type": "object",
              "properties": {
                "query": { "type": "string", "description": "What to search for, as words a search engine understands." },
                "max_results": {
                  "type": "integer",
                  "minimum": 1,
                  "maximum": {{MostResults}},
                  "description": "How many pages to return. {{DefaultResults}} if not given."
                }
              },
              "required": ["query"]
            }
            """));

    /// <param name="search">Looks the query up.</param>
    public static Tool Create(Func<string, int, CancellationToken, Task<SearchAnswer>> search) => new(
        Definition,
        (arguments, _) => new ToolIntent($"Search the web for \"{Plan(arguments).Query}\""),
        (arguments, context, cancellationToken) => RunAsync(arguments, context, search, cancellationToken));

    private static async Task<ToolOutput> RunAsync(
        JsonElement arguments,
        ToolContext context,
        Func<string, int, CancellationToken, Task<SearchAnswer>> search,
        CancellationToken cancellationToken)
    {
        var (query, count) = Plan(arguments);
        IReadOnlyList<SearchResult> found;
        try
        {
            var answer = await search(query, count, cancellationToken);
            found = answer.Results;
            if (answer.Usage is { } usage)
            {
                context.Spent?.Invoke(UsagePurposes.Search, answer.Model, usage);
            }
        }
        catch (ModelException failure)
        {
            throw new ToolException($"The search failed. {failure.Message}");
        }

        if (found.Count == 0)
        {
            return $"No pages were found for \"{query}\".";
        }

        var text = new StringBuilder($"{found.Count} pages found for \"{query}\":\n");
        for (var n = 0; n < found.Count; n++)
        {
            var excerpt = found[n].Excerpt.Trim();
            if (excerpt.Length > LongestExcerpt)
            {
                // Never inside a character.
                var cut = char.IsHighSurrogate(excerpt[LongestExcerpt - 1]) ? LongestExcerpt - 1 : LongestExcerpt;
                excerpt = $"{excerpt[..cut]} (the excerpt goes on)";
            }

            text.Append($"\n{n + 1}. {found[n].Title}\n{found[n].Url}\n{excerpt}\n");
        }

        return text.ToString();
    }

    private static (string Query, int Count) Plan(JsonElement arguments)
    {
        var query = ToolArguments.Text(arguments, "query", "what to search for").Trim();
        if (query.Length == 0)
        {
            throw new ToolException("query is required: what to search for.");
        }

        return query.Length > LongestQuery
            ? throw new ToolException($"query is longer than {LongestQuery} characters. Search for fewer words.")
            : (query, ToolArguments.Count(arguments, "max_results", 1, MostResults) ?? DefaultResults);
    }
}
