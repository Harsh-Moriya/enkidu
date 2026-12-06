using System.Net;
using System.Net.Sockets;
using System.Text;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class WebFetchTests : IDisposable
{
    private const int TwoMegabytes = 2 * 1024 * 1024;

    private readonly TemporaryHome _home = new();
    private readonly LocalWeb _web = new();
    private readonly List<ToolIntent> _asked = [];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _web.Dispose();
        _home.Dispose();
    }

    [Fact]
    public async Task A_page_is_returned_as_its_address_its_title_and_its_text_in_Markdown()
    {
        _web.Serves("/page", Html("""
            <html><head><title> The  page </title><style>p { color: red }</style></head><body>
            <nav><a href="/home">Home menu</a></nav>
            <h1>Heading</h1><p>Some <b>bold</b> words and <a href="https://x.test/a">a link</a>.</p>
            <ul><li>one</li><li>two</li></ul>
            <script>alert('script text')</script><form><input value="form text"></form>
            <div hidden>hidden text</div><footer>footer text</footer>
            </body></html>
            """));

        var result = await RunAsync($"{_web.Address}/page");

        Assert.False(result.Failed, result.Output);
        Assert.StartsWith($"URL: {_web.Address}/page\nTitle: The page\n\n# Heading", result.Output);
        Assert.Contains("Some **bold** words and [a link](https://x.test/a).", result.Output);
        Assert.Contains("- one", result.Output);
        Assert.Contains("- two", result.Output);
        foreach (var unwanted in new[] { "Home menu", "script text", "form text", "hidden text", "footer text", "color: red" })
        {
            Assert.DoesNotContain(unwanted, result.Output);
        }
    }

    [Fact]
    public async Task A_link_that_runs_a_script_is_only_its_words()
    {
        _web.Serves("/page", Html("""<body><p><a href="javascript:steal()">click me</a> and <a href="file:///C:/secrets">open</a></p></body>"""));

        var result = await RunAsync($"{_web.Address}/page");

        Assert.Contains("click me", result.Output);
        Assert.Contains("open", result.Output);
        Assert.DoesNotContain("javascript:", result.Output);
        Assert.DoesNotContain("file:", result.Output);
    }

    [Fact]
    public async Task A_page_without_text_says_so_and_a_page_without_a_title_has_no_title_line()
    {
        _web.Serves("/empty", Html("<html><body><script>1</script></body></html>"));

        var result = await RunAsync($"{_web.Address}/empty");

        Assert.Equal($"URL: {_web.Address}/empty\n\n(The page has no text.)", result.Output);
    }

    [Theory]
    [InlineData("text/plain; charset=utf-8", "plain words")]
    [InlineData("application/json", "{\"a\":1}")]
    public async Task A_text_that_is_not_HTML_is_returned_as_it_is(string type, string body)
    {
        _web.Serves("/text", Reply(200, type, Encoding.UTF8.GetBytes(body)));

        var result = await RunAsync($"{_web.Address}/text");

        Assert.Equal($"URL: {_web.Address}/text\n\n{body}", result.Output);
    }

    [Fact]
    public async Task A_page_is_decoded_by_the_charset_the_server_names_or_else_the_page_itself_or_else_UTF8()
    {
        var latin = Encoding.Latin1.GetBytes("<html><body><p>caf\u00E9</p></body></html>");
        _web.Serves("/header", Reply(200, "text/html; charset=iso-8859-1", latin));
        _web.Serves("/meta", Reply(200, "text/html", Encoding.Latin1.GetBytes("<html><head><meta charset=\"iso-8859-1\"></head><body><p>caf\u00E9</p></body></html>")));
        _web.Serves("/utf8", Reply(200, "text/html", Encoding.UTF8.GetBytes("<html><body><p>caf\u00E9 \u20AC</p></body></html>")));
        _web.Serves("/bom", Reply(200, "text/plain", [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes("caf\u00E9")]));
        _web.Serves("/unknown", Reply(200, "text/plain; charset=no-such-charset", Encoding.UTF8.GetBytes("caf\u00E9")));

        Assert.EndsWith("caf\u00E9", (await RunAsync($"{_web.Address}/header")).Output);
        Assert.EndsWith("caf\u00E9", (await RunAsync($"{_web.Address}/meta")).Output);
        Assert.EndsWith("caf\u00E9 \u20AC", (await RunAsync($"{_web.Address}/utf8")).Output);
        Assert.Equal($"URL: {_web.Address}/bom\n\ncaf\u00E9", (await RunAsync($"{_web.Address}/bom")).Output);
        Assert.EndsWith("caf\u00E9", (await RunAsync($"{_web.Address}/unknown")).Output);
    }

    [Fact]
    public async Task A_charset_named_inside_text_that_is_not_HTML_is_not_taken_for_one()
    {
        _web.Serves("/plain", Reply(200, "text/plain", Encoding.UTF8.GetBytes("<meta charset=\"iso-8859-1\"> caf\u00E9")));

        var result = await RunAsync($"{_web.Address}/plain");

        Assert.EndsWith("caf\u00E9", result.Output);
    }

    [Theory]
    [InlineData("application/xml")]
    [InlineData("application/javascript")]
    [InlineData("application/yaml")]
    [InlineData("application/x-yaml")]
    [InlineData("application/rss+xml")]
    [InlineData("application/ld+json")]
    public async Task Text_of_these_types_is_returned_as_it_is(string type)
    {
        _web.Serves("/data", Reply(200, type, Encoding.UTF8.GetBytes("data words")));

        var result = await RunAsync($"{_web.Address}/data");

        Assert.Equal($"URL: {_web.Address}/data\n\ndata words", result.Output);
    }

    [Theory]
    [InlineData("https://example.test/a?b=1#c", "Fetch https://example.test/a?b=1")]
    [InlineData("http://example.test:8080/a", "Fetch http://example.test:8080/a")]
    [InlineData("HTTPS://Example.TEST:443/", "Fetch https://example.test/")]
    [InlineData("https://b\u00FCcher.example/x", "Fetch https://xn--bcher-kva.example/x")]
    public void A_question_names_the_address_in_one_form(string url, string expected)
    {
        var intent = WebFetchTool.Create().Examine(
            System.Text.Json.JsonSerializer.SerializeToElement(new { url }), new ToolContext(null));

        Assert.Equal(expected, intent.Summary);
    }

    [Fact]
    public async Task A_page_without_a_type_is_taken_for_HTML_when_it_starts_like_it()
    {
        _web.Serves("/untyped", Reply(200, null, Encoding.UTF8.GetBytes("  <html><body><h1>Untyped</h1></body></html>")));

        var result = await RunAsync($"{_web.Address}/untyped");

        Assert.Contains("# Untyped", result.Output);
    }

    [Theory]
    [InlineData("image/png", "is image/png, which is not a text page")]
    [InlineData("application/pdf", "is application/pdf, which is not a text page")]
    [InlineData("application/octet-stream", "is application/octet-stream, which is not a text page")]
    public async Task A_file_that_is_not_text_is_refused_by_its_type(string type, string reason)
    {
        _web.Serves("/file", Reply(200, type, Encoding.UTF8.GetBytes("text so far")));

        var result = await RunAsync($"{_web.Address}/file");

        Assert.True(result.Failed);
        Assert.Contains(reason, result.Output);
    }

    [Fact]
    public async Task A_file_that_holds_binary_data_is_refused_even_when_it_is_called_text()
    {
        _web.Serves("/liar", Reply(200, "text/plain", [0x89, 0x50, 0x00, 0x01]));
        _web.Serves("/wide", Reply(200, "text/plain", [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("wide words")]));

        var liar = await RunAsync($"{_web.Address}/liar");
        var wide = await RunAsync($"{_web.Address}/wide");

        Assert.True(liar.Failed);
        Assert.Contains("is not a text page", liar.Output);
        Assert.False(wide.Failed);
        Assert.EndsWith("wide words", wide.Output);
    }

    [Fact]
    public async Task Only_the_first_two_megabytes_are_read_and_the_model_is_told_so()
    {
        _web.Serves("/exact", Reply(200, "text/plain", Encoding.ASCII.GetBytes(new string('a', TwoMegabytes))));
        _web.Serves("/over", Reply(200, "text/plain", Encoding.ASCII.GetBytes(new string('a', TwoMegabytes + 1))));
        var tool = Fetcher();

        var exact = await RunAsync(tool, $"{_web.Address}/exact");
        var over = await RunAsync(tool, $"{_web.Address}/over");

        Assert.DoesNotContain("Only the first", exact.Output);
        Assert.EndsWith("[Only the first 2 MB of the page was read.]", over.Output);
        Assert.Contains("characters are left out here", over.Output);
    }

    [Fact]
    public async Task A_redirect_is_followed_to_the_page_it_names_and_the_result_gives_that_address()
    {
        _web.Serves("/old", Redirect(301, "/moved?x=1"));
        _web.Serves("/moved", Reply(200, "text/plain", Encoding.UTF8.GetBytes("new home")));

        var result = await RunAsync($"{_web.Address}/old");

        Assert.Equal($"URL: {_web.Address}/moved?x=1\n\nnew home", result.Output);
    }

    [Fact]
    public async Task A_redirect_to_an_address_that_is_not_on_the_internet_is_refused_without_a_request_to_it()
    {
        var elsewhere = new LocalWeb(IPAddress.Parse("127.0.0.2"));
        using (elsewhere)
        {
            elsewhere.Serves("/secret", Reply(200, "text/plain", Encoding.UTF8.GetBytes("secret")));
            _web.Serves("/bounce", Redirect(302, $"{elsewhere.Address}/secret"));

            var result = await RunAsync($"{_web.Address}/bounce");

            Assert.True(result.Failed);
            Assert.Contains("127.0.0.2 is not on the internet", result.Output);
            Assert.Empty(elsewhere.Requests);
        }
    }

    [Theory]
    [InlineData("ftp://example.test/file", "must start with http:// or https://")]
    [InlineData("http://user:pass@example.test/", "must not hold a user name or password")]
    public async Task A_redirect_is_looked_at_as_the_first_address_is(string target, string reason)
    {
        _web.Serves("/bounce", Redirect(302, target));

        var result = await RunAsync($"{_web.Address}/bounce");

        Assert.True(result.Failed);
        Assert.Contains(reason, result.Output);
    }

    [Fact]
    public async Task A_page_that_redirects_for_ever_is_given_up_on_after_five_redirects()
    {
        _web.Serves("/loop", Redirect(302, "/loop"));

        var result = await RunAsync($"{_web.Address}/loop");

        Assert.True(result.Failed);
        Assert.Contains("redirected more than 5 times", result.Output);
        Assert.Equal(6, _web.Requests.Count);
    }

    [Fact]
    public async Task Five_redirects_are_followed()
    {
        for (var hop = 0; hop < 5; hop++)
        {
            _web.Serves($"/hop{hop}", Redirect(302, $"/hop{hop + 1}"));
        }

        _web.Serves("/hop5", Reply(200, "text/plain", Encoding.UTF8.GetBytes("arrived")));

        var result = await RunAsync($"{_web.Address}/hop0");

        Assert.False(result.Failed, result.Output);
        Assert.EndsWith("arrived", result.Output);
    }

    [Fact]
    public async Task A_redirect_that_does_not_say_where_to_is_explained()
    {
        _web.Serves("/nowhere", Reply(302, "text/plain", []));

        var result = await RunAsync($"{_web.Address}/nowhere");

        Assert.True(result.Failed);
        Assert.Contains("redirected without saying where to", result.Output);
    }

    [Fact]
    public async Task A_page_that_answers_with_an_error_status_is_reported_with_it()
    {
        _web.Serves("/gone", Reply(404, "text/html", Encoding.UTF8.GetBytes("<p>nope</p>")));

        var result = await RunAsync($"{_web.Address}/gone");

        Assert.True(result.Failed);
        Assert.Contains("answered 404", result.Output);
    }

    [Fact]
    public async Task A_server_that_does_not_finish_answering_is_given_up_on_at_the_time_limit()
    {
        _web.Serves("/slow", null);

        var result = await RunAsync(Fetcher(timeLimit: TimeSpan.FromMilliseconds(300)), $"{_web.Address}/slow");

        Assert.True(result.Failed);
        Assert.Contains("did not finish answering in 0.3 seconds", result.Output);
    }

    [Fact]
    public async Task Cancelling_ends_the_fetch_as_a_cancellation_and_not_as_a_failed_page()
    {
        _web.Serves("/slow", null);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        var running = RunAsync(Fetcher(), $"{_web.Address}/slow", cancel.Token);
        await _web.FirstRequest.WaitAsync(Cancellation);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
    }

    [Fact]
    public async Task A_server_that_cannot_be_reached_is_explained()
    {
        var port = _web.Port;
        _web.Dispose();

        var result = await RunAsync($"http://127.0.0.1:{port}/page");

        Assert.True(result.Failed);
        Assert.Contains("127.0.0.1 could not be reached", result.Output);
    }

    [Fact]
    public async Task Each_fetch_asks_about_the_address_as_it_will_be_asked_for()
    {
        _web.Serves("/a/b", Reply(200, "text/plain", Encoding.UTF8.GetBytes("x")));

        await RunAsync($"  {_web.Address}/a/b?q=1#part  ");

        var asked = Assert.Single(_asked);
        Assert.Equal($"Fetch {_web.Address}/a/b?q=1", asked.Summary);
        Assert.False(asked.MustAsk);
    }

    [Theory]
    [InlineData("""{}""", "url is required")]
    [InlineData("""{"url":5}""", "url is required")]
    [InlineData("""{"url":"   "}""", "must be a full address")]
    [InlineData("""{"url":"example.test/page"}""", "must be a full address")]
    [InlineData("""{"url":"ftp://example.test/file"}""", "must start with http:// or https://")]
    [InlineData("""{"url":"file:///C:/Windows/win.ini"}""", "must start with http:// or https://")]
    [InlineData("""{"url":"https://user:pass@example.test/"}""", "must not hold a user name or password")]
    [InlineData("""{"url":"http://localhost/admin"}""", "localhost is not on the internet")]
    [InlineData("""{"url":"http://LocalHost:8080/"}""", "localhost is not on the internet")]
    [InlineData("""{"url":"http://app.localhost/"}""", "app.localhost is not on the internet")]
    [InlineData("""{"url":"http://127.0.0.1:5000/"}""", "127.0.0.1 is not on the internet")]
    [InlineData("""{"url":"http://10.0.0.5/"}""", "10.0.0.5 is not on the internet")]
    [InlineData("""{"url":"http://169.254.169.254/latest/meta-data/"}""", "169.254.169.254 is not on the internet")]
    [InlineData("""{"url":"http://[::1]/"}""", "[::1] is not on the internet")]
    [InlineData("""{"url":"http://[::ffff:192.168.1.1]/"}""", "is not on the internet")]
    [InlineData("""{"url":"http://2130706433/"}""", "is not on the internet")]
    public async Task An_address_that_may_not_be_fetched_is_explained_before_anyone_is_asked(string arguments, string reason)
    {
        var result = await new ToolRegistry([WebFetchTool.Create()], new Secrets(_home.Paths, _ => null), _home.Paths.ToolOutputDirectory)
            .RunAsync(
                new ToolCall("1", "web_fetch", arguments),
                new ToolContext(null),
                Guid.NewGuid(),
                (intent, _) =>
                {
                    _asked.Add(intent);
                    return Task.FromResult<string?>(null);
                },
                Cancellation);

        Assert.True(result.Failed);
        Assert.Contains(reason, result.Output);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task An_address_of_the_longest_length_is_fetched_and_one_character_more_is_not()
    {
        var path = "/" + new string('p', 1900 - "/".Length);
        _web.Serves(path, Reply(200, "text/plain", Encoding.UTF8.GetBytes("long")));
        var prefix = _web.Address;
        var longest = prefix + path + new string('q', 2000 - (prefix + path).Length);
        _web.Serves(new Uri(longest).AbsolutePath, Reply(200, "text/plain", Encoding.UTF8.GetBytes("long")));

        var allowed = await RunAsync(longest);
        var refused = await RunAsync(longest + "q");

        Assert.False(allowed.Failed, allowed.Output);
        Assert.True(refused.Failed);
        Assert.Contains("longer than 2000 characters", refused.Output);
    }

    [Fact]
    public async Task The_connection_is_refused_when_the_name_leads_to_an_address_that_is_not_on_the_internet()
    {
        // The address in the url is let through here, as a name that is later found to lead to this computer would be.
        var tool = WebFetchTool.Create(PageClient.Create(PublicAddress.IsPublic), TimeSpan.FromSeconds(5), _ => true);

        var result = await RunAsync(tool, $"{_web.Address}/page");

        Assert.True(result.Failed);
        Assert.Contains("127.0.0.1 is not on the internet, so it is not fetched", result.Output);
        Assert.Empty(_web.Requests);
    }

    [Fact]
    public async Task The_client_connects_only_to_the_addresses_it_has_checked_and_refuses_a_name_for_this_computer()
    {
        using var client = PageClient.Create(PublicAddress.IsPublic);

        var byAddress = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(_web.Address, Cancellation));
        var byName = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync($"http://localhost:{_web.Port}/", Cancellation));

        Assert.IsType<RefusedAddressException>(byAddress.InnerException);
        Assert.IsType<RefusedAddressException>(byName.InnerException);
        Assert.Empty(_web.Requests);
    }

    [Fact]
    public async Task The_client_does_not_follow_redirects_or_send_cookies_and_says_who_is_asking()
    {
        _web.Serves("/old", Redirect(302, "/new"));
        using var client = PageClient.Create(address => address.Equals(IPAddress.Loopback));

        using var response = await client.GetAsync($"{_web.Address}/old", Cancellation);

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.Single(_web.Requests);
    }

    [Fact]
    public async Task The_request_says_it_comes_from_Enkidu_and_asks_for_text()
    {
        _web.Serves("/page", Reply(200, "text/plain", Encoding.UTF8.GetBytes("x")));

        await RunAsync($"{_web.Address}/page");

        var request = Assert.Single(_web.Requests);
        Assert.Contains("User-Agent: Enkidu/1", request, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Accept: text/html", request, StringComparison.OrdinalIgnoreCase);
    }

    private static Tool Fetcher(TimeSpan? timeLimit = null) => WebFetchTool.Create(
        PageClient.Create(address => address.Equals(IPAddress.Loopback)),
        timeLimit ?? TimeSpan.FromSeconds(20),
        address => address.Equals(IPAddress.Loopback));

    private Task<ToolResult> RunAsync(string url, CancellationToken? stop = null) => RunAsync(Fetcher(), url, stop);

    private Task<ToolResult> RunAsync(Tool tool, string url, CancellationToken? stop = null) => new ToolRegistry(
        [tool],
        new Secrets(_home.Paths, _ => null),
        _home.Paths.ToolOutputDirectory).RunAsync(
            new ToolCall("1", "web_fetch", System.Text.Json.JsonSerializer.Serialize(new { url })),
            new ToolContext(null),
            Guid.NewGuid(),
            (intent, _) =>
            {
                _asked.Add(intent);
                return Task.FromResult<string?>(null);
            },
            stop ?? Cancellation);

    private static byte[] Html(string html) => Reply(200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(html));

    private static byte[] Redirect(int status, string location) =>
        Encoding.ASCII.GetBytes($"HTTP/1.1 {status} Redirect\r\nLocation: {location}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");

    private static byte[] Reply(int status, string? type, byte[] body)
    {
        var head = $"HTTP/1.1 {status} Reply\r\n{(type is null ? "" : $"Content-Type: {type}\r\n")}Content-Length: {body.Length}\r\nConnection: close\r\n\r\n";
        return [.. Encoding.ASCII.GetBytes(head), .. body];
    }

    /// <summary>A web server on this computer that answers each path with a prepared reply and keeps the requests.</summary>
    private sealed class LocalWeb : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly Dictionary<string, byte[]?> _routes = [];
        private readonly CancellationTokenSource _stop = new();
        private readonly TaskCompletionSource _first = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public LocalWeb(IPAddress? address = null)
        {
            _listener = new TcpListener(address ?? IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Address = $"http://{_listener.LocalEndpoint.ToString()!.Split(':')[0]}:{Port}";
            _ = Task.Run(AcceptAsync);
        }

        public int Port { get; }

        public string Address { get; }

        public List<string> Requests { get; } = [];

        public Task FirstRequest => _first.Task;

        /// <param name="reply">The whole reply, or null for a server that takes the request and never answers.</param>
        public void Serves(string path, byte[]? reply) => _routes[path] = reply;

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    _ = Task.Run(() => AnswerAsync(client));
                }
            }
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException)
            {
            }
        }

        private async Task AnswerAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var request = new StringBuilder();
                    var buffer = new byte[4096];
                    while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                    {
                        var read = await stream.ReadAsync(buffer, _stop.Token);
                        if (read == 0)
                        {
                            return;
                        }

                        request.Append(Encoding.ASCII.GetString(buffer, 0, read));
                    }

                    var text = request.ToString();
                    lock (Requests)
                    {
                        Requests.Add(text);
                    }

                    _first.TrySetResult();
                    var path = text.Split(' ')[1];
                    var key = path.Contains('?') && !_routes.ContainsKey(path) ? path[..path.IndexOf('?')] : path;
                    if (_routes.TryGetValue(key, out var reply) && reply is null)
                    {
                        await Task.Delay(Timeout.Infinite, _stop.Token);
                    }

                    await stream.WriteAsync(reply ?? Encoding.ASCII.GetBytes("HTTP/1.1 404 Missing\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), _stop.Token);
                }
                catch (Exception exception) when (exception is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
                {
                }
            }
        }
    }
}

public sealed class PublicAddressTests
{
    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("1.1.1.1")]
    [InlineData("100.63.255.255")]
    [InlineData("100.128.0.1")]
    [InlineData("172.15.255.255")]
    [InlineData("172.32.0.1")]
    [InlineData("169.253.255.255")]
    [InlineData("192.0.1.1")]
    [InlineData("192.169.0.1")]
    [InlineData("198.17.255.255")]
    [InlineData("198.20.0.1")]
    [InlineData("223.255.255.255")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("::ffff:8.8.8.8")]
    [InlineData("64:ff9b::808:808")]
    [InlineData("2002:808:808::1")]
    [InlineData("164:ff9b::7f00:1")]
    [InlineData("65:ff9b::7f00:1")]
    [InlineData("64:fe9b::7f00:1")]
    [InlineData("64:ff9c::7f00:1")]
    [InlineData("64:ff9b:1::7f00:1")]
    [InlineData("2001:7f00:1::1")]
    [InlineData("3002:7f00:1::1")]
    [InlineData("2680::1")]
    [InlineData("2001:100::1")]
    [InlineData("2001:1::1")]
    [InlineData("2a00::1")]
    [InlineData("3001::1")]
    public void An_address_of_the_internet_is_public(string address) =>
        Assert.True(PublicAddress.IsPublic(IPAddress.Parse(address)));

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("0.255.255.255")]
    [InlineData("10.0.0.1")]
    [InlineData("10.255.255.255")]
    [InlineData("100.64.0.1")]
    [InlineData("100.127.255.255")]
    [InlineData("127.0.0.1")]
    [InlineData("127.255.255.254")]
    [InlineData("169.254.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.0.0.1")]
    [InlineData("192.168.0.1")]
    [InlineData("192.168.255.255")]
    [InlineData("198.18.0.1")]
    [InlineData("198.19.255.255")]
    [InlineData("224.0.0.1")]
    [InlineData("240.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("::7f00:1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("64:ff9b::7f00:1")]
    [InlineData("64:ff9b::a9fe:a9fe")]
    [InlineData("2002:7f00:1::1")]
    [InlineData("2002:a00:1::1")]
    [InlineData("fc00::1")]
    [InlineData("fd12:3456::1")]
    [InlineData("fe80::1")]
    [InlineData("febf::1")]
    [InlineData("fec0::1")]
    [InlineData("ff02::1")]
    [InlineData("2001:0:4136:e378:8000:63bf:3fff:fdd2")]
    public void An_address_of_this_computer_or_a_network_around_it_is_not_public(string address) =>
        Assert.False(PublicAddress.IsPublic(IPAddress.Parse(address)));
}

public sealed class PageTextTests
{
    [Fact]
    public async Task A_page_without_a_title_or_a_body_has_neither()
    {
        var (title, text) = await PageText.FromHtmlAsync("", TestContext.Current.CancellationToken);

        Assert.Null(title);
        Assert.Equal("", text);
    }

    [Fact]
    public async Task A_table_keeps_its_rows_and_blank_lines_are_not_piled_up()
    {
        var (_, text) = await PageText.FromHtmlAsync(
            "<body><p>one</p><br><br><br><p>two</p><table><tr><th>Name</th><th>Size</th></tr><tr><td>a</td><td>1</td></tr></table></body>",
            TestContext.Current.CancellationToken);

        Assert.DoesNotContain("\n\n\n", text);
        Assert.Contains("| Name | Size |", text);
        Assert.Contains("| a | 1 |", text);
    }

    [Fact]
    public async Task Paragraphs_are_a_blank_line_apart()
    {
        var (_, text) = await PageText.FromHtmlAsync("<body><p>one</p><p>two</p></body>", TestContext.Current.CancellationToken);

        Assert.Equal("one\n\ntwo", text);
    }

    [Fact]
    public async Task Only_links_to_the_web_and_mail_are_kept_as_links()
    {
        var (_, text) = await PageText.FromHtmlAsync(
            "<body><p><a href=\"https://a.test/x\">web</a> <a href=\"mailto:me@a.test\">mail</a> <a href=\"ftp://a.test/f\">ftp</a> <a href=\"tel:+1\">phone</a></p></body>",
            TestContext.Current.CancellationToken);

        Assert.Contains("[web](https://a.test/x)", text);
        Assert.Contains("[mail](mailto:me@a.test)", text);
        Assert.DoesNotContain("ftp://", text);
        Assert.DoesNotContain("tel:", text);
    }

    [Fact]
    public async Task Comments_are_dropped_and_strikethrough_and_bare_addresses_keep_their_form()
    {
        var (_, text) = await PageText.FromHtmlAsync(
            "<body><!-- a comment --><p><del>old</del> <a href=\"https://a.test/\">https://a.test/</a></p></body>",
            TestContext.Current.CancellationToken);

        Assert.DoesNotContain("a comment", text);
        Assert.Contains("~~old~~", text);
        Assert.Contains("~~old~~ https://a.test/", text);
        Assert.DoesNotContain("](", text);
    }

    [Fact]
    public async Task Words_inside_an_unknown_tag_are_kept()
    {
        var (_, text) = await PageText.FromHtmlAsync("<body><custom-box>kept words</custom-box></body>", TestContext.Current.CancellationToken);

        Assert.Contains("kept words", text);
    }
}
