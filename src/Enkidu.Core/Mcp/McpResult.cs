using System.Text;
using Enkidu.Contracts;
using Enkidu.Core.Tools;
using ModelContextProtocol.Protocol;

namespace Enkidu.Core.Mcp;

/// <summary>What a server answers to a call, as what the model is told.</summary>
internal static class McpResult
{
    /// <exception cref="ToolException">The server says the call failed.</exception>
    public static ToolOutput Of(string server, CallToolResult result)
    {
        var text = new StringBuilder();
        var images = new List<ToolImage>();
        foreach (var block in result.Content)
        {
            switch (block)
            {
                case TextContentBlock { Text: var words }:
                    Line(text, words);
                    break;

                case ImageContentBlock image:
                    var data = image.DecodedData.ToArray();
                    // The bytes are believed over the type the server declares, as for any other image.
                    if (ImageRules.MediaTypeOf(data) is { } type && data.Length <= ImageRules.MostBytes)
                    {
                        images.Add(new ToolImage(type, data));
                    }
                    else
                    {
                        Line(text, $"[An image the model cannot be shown: {data.Length} bytes of {image.MimeType}.]");
                    }

                    break;

                case EmbeddedResourceBlock { Resource: TextResourceContents resource }:
                    Line(text, resource.Text);
                    break;

                case EmbeddedResourceBlock { Resource: var resource }:
                    Line(text, $"[A resource that is not text: {resource.Uri}, {resource.MimeType}.]");
                    break;

                case ResourceLinkBlock link:
                    Line(text, $"[A link to {link.Uri}{(string.IsNullOrEmpty(link.Name) ? "" : $", {link.Name}")}.]");
                    break;

                default:
                    Line(text, $"[Content of the kind {block.Type}, which cannot be shown.]");
                    break;
            }
        }

        if (text.Length == 0 && images.Count == 0 && result.StructuredContent is { } structured)
        {
            Line(text, structured.GetRawText());
        }

        var words2 = text.ToString().TrimEnd();
        if (result.IsError == true)
        {
            throw new ToolException($"The MCP server {server} reported an error:\n{(words2.Length == 0 ? "(It said nothing more.)" : words2)}");
        }

        return new ToolOutput(words2.Length == 0 && images.Count == 0 ? "(No output.)" : words2, images.Count == 0 ? null : images);
    }

    private static void Line(StringBuilder text, string words)
    {
        if (text.Length > 0)
        {
            text.Append('\n');
        }

        text.Append(words);
    }
}
