using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

// A small MCP server for tests. It speaks over standard input and output, or with --http over a loopback address it
// prints as its first line. With --bearer <token> it refuses requests that do not carry that token. With --sign-in it has
// a sign-in of its own, as a hosted server does: POST /revoke ends every sign-in it gave. With --google it stands in for
// Google, and with --microsoft for Microsoft. With --browser-tools
// it also has tools named as a browser's are, which keep what they are sent in the folder of --output-dir.

// Windows cannot delete the folder a process is in, and on Windows a program that is killed for not ending may still be in
// it for a moment after whoever killed it has gone on. So the folder it was started in is left at once, and remembered for
// the names that are given without a folder.
StubTools.StartedIn = Environment.CurrentDirectory;
Environment.CurrentDirectory = AppContext.BaseDirectory;

if (args.Contains("--fail"))
{
    // A program that cannot start says why, at length, and ends.
    for (var line = 1; line <= 25; line++)
    {
        Console.Error.WriteLine($"line {line}");
    }

    if (Environment.GetEnvironmentVariable("STUB_SAYS") is { } said)
    {
        Console.Error.WriteLine(said);
    }

    return 1;
}

if (args.Contains("--hang"))
{
    // A program that never answers the first request.
    await Task.Delay(Timeout.Infinite);
}

// A program that started before and no longer does, once the file named after --fail-when is there.
if (args.SkipWhile(argument => argument != "--fail-when").Skip(1).FirstOrDefault() is { } flag && File.Exists(flag))
{
    return 1;
}

var bearer = args.SkipWhile(argument => argument != "--bearer").Skip(1).FirstOrDefault();
if (args.Contains("--http"))
{
    var web = WebApplication.CreateBuilder();
    web.Logging.ClearProviders();
    web.WebHost.UseUrls("http://127.0.0.1:0");
    var hosted = web.Services.AddMcpServer().WithHttpTransport(options => options.Stateless = true);
    if (args.Contains("--google"))
    {
        hosted.WithTools<StubGoogleTools>();
    }
    else
    {
        hosted.WithTools<StubTools>();
    }

    var app = web.Build();
    if (args.Contains("--google"))
    {
        app.MapGoogle();
    }

    if (args.Contains("--microsoft"))
    {
        app.MapMicrosoft();
    }

    if (args.Contains("--sign-in"))
    {
        app.MapSignIn();
    }

    app.Use(async (context, next) =>
    {
        if (bearer is not null && context.Request.Headers.Authorization != $"Bearer {bearer}")
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        await next();
    });
    if (!args.Contains("--google"))
    {
        app.MapMcp("/mcp");
    }

    await app.StartAsync();
    Console.WriteLine($"{app.Urls.First()}/mcp");
    await app.WaitForShutdownAsync();
}
else
{
    var host = Host.CreateApplicationBuilder();
    host.Logging.ClearProviders();
    var server = host.Services.AddMcpServer().WithStdioServerTransport().WithTools<StubTools>();
    if (args.Contains("--browser-tools"))
    {
        StubBrowserTools.Folder = Path.Combine(StubTools.StartedIn, args.SkipWhile(argument => argument != "--output-dir").Skip(1).First());
        server.WithTools<StubBrowserTools>();
    }

    await host.Build().RunAsync();
}

return 0;

[McpServerToolType]
internal sealed class StubTools
{
    public static string StartedIn { get; set; } = "";

    [McpServerTool(Name = "echo"), Description("Says the text back.")]
    public static string Echo([Description("What to say.")] string text) => $"echo: {text}";

    [McpServerTool(Name = "add"), Description("Adds two whole numbers.")]
    public static string Add(int a, int b) => (a + b).ToString(System.Globalization.CultureInfo.InvariantCulture);

    [McpServerTool(Name = "environment"), Description("The value of an environment variable of the server.")]
    public static string Environment(string name) => System.Environment.GetEnvironmentVariable(name) ?? "(unset)";

    [McpServerTool(Name = "process_id"), Description("The number of the server's process.")]
    public static string ProcessId() => System.Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    [McpServerTool(Name = "client"), Description("Who the server was called by.")]
    public static string Client(McpServer server) => $"{server.ClientInfo?.Name} {server.ClientInfo?.Version}";

    [McpServerTool(Name = "fail"), Description("Always reports an error.")]
    public static CallToolResult Fail() =>
        new() { IsError = true, Content = [new TextContentBlock { Text = "It went wrong, as asked." }] };

    [McpServerTool(Name = "picture"), Description("A one pixel image.")]
    public static CallToolResult Picture() => new()
    {
        Content =
        [
            new TextContentBlock { Text = "Here it is." },
            ImageContentBlock.FromBytes(
                Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="),
                "image/png"),
        ],
    };

    [McpServerTool(Name = "slow"), Description("Answers after some seconds.")]
    public static async Task<string> Slow(int seconds, CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(seconds), cancellationToken);
        return "done";
    }

    [McpServerTool(Name = "crash"), Description("Ends the server.")]
    public static string Crash()
    {
        System.Environment.Exit(3);
        return "";
    }

    [McpServerTool(Name = "do.it"), Description("A tool whose name a model would not accept.")]
    public static string DoIt() => "done it";

    [McpServerTool(Name = "read"), Description("The text of a file, or why it cannot be read.")]
    public static string Read(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"unreadable: {exception.Message}";
        }
    }

    [McpServerTool(Name = "write"), Description("Writes the text to a file, and says whether it could.")]
    public static string Write(string path, string text)
    {
        try
        {
            File.WriteAllText(Path.Combine(StartedIn, path), text);
            return "written";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"unwritable: {exception.Message}";
        }
    }

    [McpServerTool(Name = "connect"), Description("Says whether a connection to a port of this computer can be made.")]
    public static async Task<string> Connect(int port, CancellationToken cancellationToken)
    {
        using var client = new System.Net.Sockets.TcpClient();
        try
        {
            await client.ConnectAsync(System.Net.IPAddress.Loopback, port, cancellationToken);
            return "connected";
        }
        catch (System.Net.Sockets.SocketException)
        {
            return "refused";
        }
    }
}

[McpServerToolType]
internal sealed class StubBrowserTools
{
    public static string Folder { get; set; } = "";

    [McpServerTool(Name = "browser_snapshot"), Description("What the page holds, and whose it is.")]
    public static string Snapshot() => $"page of process {System.Environment.ProcessId}";

    [McpServerTool(Name = "browser_navigate"), Description("Opens an address.")]
    public static string Navigate(string url) => $"opened {url}";

    [McpServerTool(Name = "browser_evaluate"), Description("Runs a function in the page.")]
    public static string Evaluate(string function) => "ran";

    // Keeps the code it was sent in code.js, and answers as reply.txt says, with the code where {code} stands: a sign-in
    // that worked if there is none. A reply beginning "error:" is reported as an error, "hang" never answers and
    // "crash" ends the server.
    [McpServerTool(Name = "browser_run_code_unsafe"), Description("Runs code against the browser.")]
    public static async Task<CallToolResult> RunCode(string code, CancellationToken cancellationToken)
    {
        File.WriteAllText(Path.Combine(Folder, "code.js"), code);
        var file = Path.Combine(Folder, "reply.txt");
        var reply = File.Exists(file)
            ? File.ReadAllText(file)
            : "### Result\n{\"address\":\"https://example.com/home\",\"cleared\":false}\n### Ran Playwright code\n```js\n{code}\n```";
        if (reply == "hang")
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        if (reply == "crash")
        {
            System.Environment.Exit(3);
        }

        var error = reply.StartsWith("error:", StringComparison.Ordinal);
        var words = (error ? reply["error:".Length..] : reply).Replace("{code}", code, StringComparison.Ordinal);
        return new CallToolResult { IsError = error, Content = [new TextContentBlock { Text = words }] };
    }
}
