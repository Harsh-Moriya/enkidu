using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;
using ReverseMarkdown;

namespace Enkidu.Core.Tools;

/// <summary>The words of a web page, as Markdown.</summary>
internal static partial class PageText
{
    // What a person reading the page does not read, and what a program could be told by or hidden in.
    private const string NotText =
        "script, style, noscript, template, svg, canvas, iframe, object, embed, nav, footer, aside, form, dialog, [hidden]";

    private static readonly Converter Markdown = new(Configure());

    private static Config Configure()
    {
        var config = new Config
        {
            GithubFlavored = true,
            Tags = { Unknown = Config.UnknownTagsOption.Bypass },
            Formatting = { RemoveComments = true },
            Links = { SmartHref = true },
        };
        // A link that runs a script, or opens a file of this computer, is only its words.
        config.Links.WhitelistedSchemes.Clear();
        foreach (var scheme in new[] { "http", "https", "mailto" })
        {
            config.Links.WhitelistedSchemes.Add(scheme);
        }

        return config;
    }

    /// <returns>The page's title, if it has one, and its text.</returns>
    public static async Task<(string? Title, string Text)> FromHtmlAsync(string html, CancellationToken cancellationToken)
    {
        var document = await new HtmlParser().ParseDocumentAsync(html, cancellationToken);
        foreach (var element in document.QuerySelectorAll(NotText).ToList())
        {
            element.Remove();
        }

        var title = document.Title?.Trim();
        // The converter ends lines as the platform does, and the same text is wanted on every one.
        var markdown = Markdown.Convert(document.Body?.InnerHtml ?? "").Replace("\r\n", "\n");
        var text = BlankLines().Replace(markdown, "\n\n").Trim();
        return (string.IsNullOrEmpty(title) ? null : title, text);
    }

    [GeneratedRegex(@"\n[ \t]*(\n[ \t]*)+")]
    private static partial Regex BlankLines();
}
