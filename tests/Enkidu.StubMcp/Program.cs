using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

// A small MCP server for tests. It speaks over standard input and output, or with --http over a loopback address it
// prints as its first line. With --bearer <token> it refuses requests that do not carry that token.
var bearer = args.SkipWhile(argument => argument != "--bearer").Skip(1).FirstOrDefault();
if (args.Contains("--http"))
{
    var web = WebApplication.CreateBuilder();
    web.Logging.ClearProviders();
    web.WebHost.UseUrls("http://127.0.0.1:0");
    web.Services.AddMcpServer().WithHttpTransport(options => options.Stateless = true).WithTools<StubTools>();
    var app = web.Build();
    app.Use(async (context, next) =>
    {
        if (bearer is not null && context.Request.Headers.Authorization != $"Bearer {bearer}")
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        await next();
    });
    app.MapMcp("/mcp");
    await app.StartAsync();
    Console.WriteLine($"{app.Urls.First()}/mcp");
    await app.WaitForShutdownAsync();
}
else
{
    var host = Host.CreateApplicationBuilder();
    host.Logging.ClearProviders();
    host.Services.AddMcpServer().WithStdioServerTransport().WithTools<StubTools>();
    await host.Build().RunAsync();
}

[McpServerToolType]
internal sealed class StubTools
{
    [McpServerTool(Name = "echo"), Description("Says the text back.")]
    public static string Echo([Description("What to say.")] string text) => $"echo: {text}";

    [McpServerTool(Name = "add"), Description("Adds two whole numbers.")]
    public static string Add(int a, int b) => (a + b).ToString(System.Globalization.CultureInfo.InvariantCulture);

    [McpServerTool(Name = "environment"), Description("The value of an environment variable of the server.")]
    public static string Environment(string name) => System.Environment.GetEnvironmentVariable(name) ?? "(unset)";

    [McpServerTool(Name = "process_id"), Description("The number of the server's process.")]
    public static string ProcessId() => System.Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);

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
}
