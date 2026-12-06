using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tools;

/// <summary>The tool <c>web_fetch</c>: the text of a page on the internet.</summary>
public static partial class WebFetchTool
{
    private const int MostBytes = 2 * 1024 * 1024;

    private const int MostRedirects = 5;

    private const int LongestUrl = 2000;

    private static readonly TimeSpan DefaultTimeLimit = TimeSpan.FromSeconds(30);

    private static readonly ToolDefinition Definition = new(
        "web_fetch",
        "Fetches a page of the web and returns its text, as Markdown for an HTML page. Only addresses on the internet "
        + "can be fetched, not ones on this computer or its network. At most the first 2 MB of a page are read, "
        + "and only text pages: not images, PDFs or other files.",
        JsonElement.Parse(
            """
            {
              "type": "object",
              "properties": {
                "url": { "type": "string", "description": "The address of the page, starting with http:// or https://." }
              },
              "required": ["url"]
            }
            """));

    static WebFetchTool() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>Refuses every address that is not on the internet.</summary>
    public static Tool Create() => Create(PageClient.Create(PublicAddress.IsPublic), DefaultTimeLimit, PublicAddress.IsPublic);

    /// <param name="allowed">Whether an address, written out in a url, is on the internet.</param>
    internal static Tool Create(HttpClient http, TimeSpan timeLimit, Func<IPAddress, bool> allowed) => new(
        Definition,
        (arguments, _) => Examine(arguments, allowed),
        (arguments, _, cancellationToken) => RunAsync(arguments, http, timeLimit, allowed, cancellationToken));

    private static ToolIntent Examine(JsonElement arguments, Func<IPAddress, bool> allowed)
    {
        var uri = Address(arguments, allowed);
        // Shown as it will be asked for, with the name of the server in the form it is looked up by.
        var shown = $"{uri.Scheme}://{uri.IdnHost}{(uri.IsDefaultPort ? "" : $":{uri.Port}")}{uri.PathAndQuery}";
        return new ToolIntent($"Fetch {shown}");
    }

    private static async Task<string> RunAsync(
        JsonElement arguments, HttpClient http, TimeSpan timeLimit, Func<IPAddress, bool> allowed, CancellationToken cancellationToken)
    {
        var uri = Address(arguments, allowed);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeLimit);
        try
        {
            return await FetchAsync(uri, http, allowed, limit.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ToolException($"{uri.Host} did not finish answering in {timeLimit.TotalSeconds:0.##} seconds.");
        }
        catch (HttpRequestException exception)
        {
            throw exception.InnerException is RefusedAddressException
                ? new ToolException($"{uri.Host} is not on the internet, so it is not fetched.")
                : new ToolException($"{uri.Host} could not be reached: {exception.Message}");
        }
    }

    private static async Task<string> FetchAsync(Uri start, HttpClient http, Func<IPAddress, bool> allowed, CancellationToken cancellationToken)
    {
        var uri = start;
        for (var redirects = 0; ; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Enkidu", "1"));
            request.Headers.Accept.ParseAdd("text/html,application/xhtml+xml;q=0.9,text/plain;q=0.8,*/*;q=0.1");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                if (response.Headers.Location is not { } next)
                {
                    throw new ToolException($"{uri.Host} redirected without saying where to.");
                }

                if (redirects == MostRedirects)
                {
                    throw new ToolException($"{start.Host} redirected more than {MostRedirects} times.");
                }

                // Looked at as the first address was, since a redirect can lead anywhere.
                uri = Checked(next.IsAbsoluteUri ? next : new Uri(uri, next), allowed);
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new ToolException($"{uri} answered {(int)response.StatusCode} ({response.ReasonPhrase}).");
            }

            return await ReadAsync(uri, response, cancellationToken);
        }
    }

    private static async Task<string> ReadAsync(Uri uri, HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var type = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
        var bytes = new byte[MostBytes + 1];
        var length = 0;
        await using (var body = await response.Content.ReadAsStreamAsync(cancellationToken))
        {
            int read;
            while (length < bytes.Length && (read = await body.ReadAsync(bytes.AsMemory(length), cancellationToken)) > 0)
            {
                length += read;
            }
        }

        var cut = length > MostBytes;
        length = Math.Min(length, MostBytes);
        if (Array.IndexOf(bytes, (byte)0, 0, length) >= 0 && !IsWide(bytes))
        {
            throw new ToolException($"{uri} is not a text page{(type is null ? "" : $", but {type}")}.");
        }

        var isHtml = type is "text/html" or "application/xhtml+xml" || (type is null && LooksLikeHtml(bytes, length));
        if (type is not null && !isHtml && !IsText(type))
        {
            throw new ToolException($"{uri} is {type}, which is not a text page.");
        }

        var text = Decode(bytes, length, response.Content.Headers.ContentType?.CharSet, isHtml);
        var title = (string?)null;
        if (isHtml)
        {
            (title, text) = await PageText.FromHtmlAsync(text, cancellationToken);
        }

        var result = new StringBuilder($"URL: {uri}\n");
        if (title is not null)
        {
            result.Append($"Title: {title}\n");
        }

        result.Append('\n').Append(text.Length == 0 ? "(The page has no text.)" : text);
        if (cut)
        {
            result.Append($"\n\n[Only the first {MostBytes / (1024 * 1024)} MB of the page was read.]");
        }

        return result.ToString();
    }

    /// <summary>The address in the call, if it is one that may be fetched.</summary>
    private static Uri Address(JsonElement arguments, Func<IPAddress, bool> allowed)
    {
        var text = ToolArguments.Text(arguments, "url", "the address of the page").Trim();
        if (text.Length > LongestUrl)
        {
            throw new ToolException($"url is longer than {LongestUrl} characters.");
        }

        return Uri.TryCreate(text, UriKind.Absolute, out var uri)
            ? Checked(uri, allowed)
            : throw new ToolException("url must be a full address, starting with http:// or https://.");
    }

    // Looks only at the address as written. A name that leads to this computer is stopped when it is connected to.
    private static Uri Checked(Uri uri, Func<IPAddress, bool> allowed)
    {
        if (uri.Scheme is not ("http" or "https"))
        {
            throw new ToolException("url must start with http:// or https://.");
        }

        if (uri.UserInfo.Length > 0)
        {
            throw new ToolException("url must not hold a user name or password.");
        }

        var host = uri.IdnHost;
        var onThisComputer = host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
        if (onThisComputer || (IPAddress.TryParse(host, out var address) && !allowed(address)))
        {
            throw new ToolException($"{uri.Host} is not on the internet, so it is not fetched.");
        }

        return uri;
    }

    private static bool IsText(string type) =>
        type.StartsWith("text/", StringComparison.Ordinal)
        || type is "application/json" or "application/xml" or "application/javascript" or "application/x-yaml"
            or "application/yaml" or "application/rss+xml" or "application/atom+xml"
        || type.EndsWith("+json", StringComparison.Ordinal) || type.EndsWith("+xml", StringComparison.Ordinal);

    // A server that sends no type, as some do for plain pages.
    private static bool LooksLikeHtml(byte[] bytes, int length) =>
        Encoding.ASCII.GetString(bytes, 0, Math.Min(length, 512)).TrimStart().StartsWith('<');

    // Text in UTF-16 holds null bytes and is no binary file.
    private static bool IsWide(byte[] bytes) => bytes is [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..];

    private static string Decode(byte[] bytes, int length, string? charset, bool isHtml)
    {
        var (encoding, mark) = bytes switch
        {
            [0xEF, 0xBB, 0xBF, ..] => (Encoding.UTF8, 3),
            [0xFF, 0xFE, ..] => (Encoding.Unicode, 2),
            [0xFE, 0xFF, ..] => (Encoding.BigEndianUnicode, 2),
            _ => (Named(charset) ?? (isHtml ? Named(DeclaredCharset(bytes, length)) : null) ?? Encoding.UTF8, 0),
        };
        return encoding.GetString(bytes, mark, length - mark);
    }

    private static Encoding? Named(string? name)
    {
        try
        {
            return string.IsNullOrWhiteSpace(name) ? null : Encoding.GetEncoding(name.Trim('"', '\'', ' '));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    // The page's own statement of its encoding, in the first part of it.
    private static string? DeclaredCharset(byte[] bytes, int length) =>
        Declaration().Match(Encoding.Latin1.GetString(bytes, 0, Math.Min(length, 2048))) is { Success: true } found
            ? found.Groups[1].Value
            : null;

    [GeneratedRegex("""<meta[^>]+charset\s*=\s*["']?([\w-]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex Declaration();
}
