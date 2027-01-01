using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using Enkidu.Contracts;
using Enkidu.Core.Accounts;
using Enkidu.Core.Mcp;
using Enkidu.Core.Tools;
using ModelContextProtocol.Authentication;

namespace Enkidu.Core.Tests;

public sealed class GoogleTests : IDisposable
{
    private readonly TemporaryHome _home = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _home.Dispose();

    [Fact]
    public async Task The_users_thinking_is_not_counted_against_the_time_limit_of_a_call()
    {
        var (process, url) = await StubMcp.StartHttpAsync(google: true);
        try
        {
            var accounts = new AccountStore(_home.Paths);
            var google = new Google(accounts, TimeProvider.System, url[..^"/mcp".Length]);
            await SignInAsync(google);
            var server = McpConfig.Scan(_home.Paths, null).Servers.Single() with { TimeoutSeconds = 2 };
            await using var servers = new McpServers(
                new Secrets(_home.Paths, _ => null), Sandbox.ForTests(new SandboxSettings(), [], []), accounts: accounts, google: google);
            await servers.StartAsync(server, null, Cancellation);

            var sent = await servers.CallAsync(
                server, null, "send_message", JsonElement.Parse("""{"to":"a@example.com","subject":"s"}"""), Cancellation,
                ask: async (_, token) =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), token);
                    return null;
                });

            Assert.Contains("sent to a@example.com", sent.Text);
        }
        finally
        {
            process.Kill();
            await process.WaitForExitAsync(CancellationToken.None);
            process.Dispose();
        }
    }

    [Fact]
    public void The_users_own_server_of_the_same_name_takes_its_place_and_is_not_the_accounts()
    {
        new AccountStore(_home.Paths).Put(Google.Key, new Account(
            new TokenContainer { TokenType = "Bearer", AccessToken = "a", ObtainedAt = DateTimeOffset.UtcNow }, Services: ["gmail"]));
        var without = McpConfig.Scan(_home.Paths, null).Servers.Single();
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.McpFile, "servers:\n  gmail:\n    url: https://mail.example/mcp\n");

        var with = McpConfig.Scan(_home.Paths, null).Servers.Single();

        Assert.Equal(("gmail", Google.Key), (without.Name, without.Account));
        Assert.Equal((new Uri("https://mail.example/mcp"), null), (with.Url, with.Account));
        Assert.Null(McpConfig.ScanAll(_home.Paths).Servers.Single().Account);
    }

    [Theory]
    [InlineData(Google.Key, "search_threads", true)]
    // One Google does not document, and one of a server of the user's own that has the same name.
    [InlineData(Google.Key, "mystery", false)]
    [InlineData(null, "search_threads", false)]
    public async Task Only_a_documented_tool_of_the_accounts_server_goes_ahead_without_a_rule(string? account, string tool, bool goes)
    {
        var server = new McpServerDefinition(
            "gmail", "Mail", Command: null, [], new Dictionary<string, string>(), new Uri("https://mail.example/mcp"),
            new Dictionary<string, string>(), TimeoutSeconds: 60, Account: account);
        await using var servers = new McpServers(new Secrets(_home.Paths, _ => null), Sandbox.ForTests(new SandboxSettings(), [], []));
        var described = new ModelContextProtocol.Protocol.Tool { Name = tool, InputSchema = JsonElement.Parse("""{"type":"object"}""") };

        var made = McpTool.Create(server, [described], servers).Single();

        Assert.Equal(goes, made.Examine(JsonElement.Parse("{}"), null!).AllowedUnlessListed);
    }

    [Fact]
    public async Task A_part_whose_rights_were_not_granted_stays_off()
    {
        var (process, url) = await StubMcp.StartHttpAsync(google: true);
        try
        {
            var google = new Google(new AccountStore(_home.Paths), TimeProvider.System, url[..^"/mcp".Length]);

            // The stand-in grants nothing of Drive to this client, as when the user leaves it unticked.
            await SignInAsync(google, "stub-without-drive", "gmail", "drive");
            Assert.Equal(["gmail"], google.Account!.Services);
            google.Switch(["gmail", "drive"]);

            Assert.Equal(["gmail"], google.Account!.Services);
        }
        finally
        {
            process.Kill();
            await process.WaitForExitAsync(CancellationToken.None);
            process.Dispose();
        }
    }

    private static async Task SignInAsync(Google google, string client = "stub-client", params string[] services)
    {
        var back = new Uri("https://enkidu.test/oauth/callback");
        var verifier = "a-verifier-of-the-test-that-is-long-enough-to-be-one";
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        using var browser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        using var answered = await browser.GetAsync(
            google.SignInPage(client, back, AccountService.Of(Google.Key).Where(one => services.Length == 0 ? one.Id == "gmail" : services.Contains(one.Id)), "state", challenge), Cancellation);
        var code = HttpUtility.ParseQueryString(answered.Headers.Location!.Query)["code"]!;
        await google.SignInAsync(client, "stub-secret", code, verifier, back, services.Length == 0 ? ["gmail"] : services, Cancellation);
    }
}
