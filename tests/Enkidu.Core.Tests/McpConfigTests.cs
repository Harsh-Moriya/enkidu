using Enkidu.Contracts;
using Enkidu.Core.CustomTools;
using Enkidu.Core.Mcp;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class McpConfigTests : IDisposable
{
    private readonly TemporaryHome _home = new();

    public void Dispose() => _home.Dispose();

    private void Put(string yaml, string? space = null)
    {
        var file = _home.Paths.McpFileOf(space);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, yaml);
    }

    private McpScan Scan(string? space = null) => McpConfig.Scan(_home.Paths, space);

    [Fact]
    public void A_local_and_a_remote_server_are_read_with_everything_the_file_gives()
    {
        var folder = OperatingSystem.IsWindows() ? @"C:\srv\files" : "/srv/files";
        Put(
            $$"""
            servers:
              files:
                description: Reads and writes files
                command: npx
                args: ["-y", "@modelcontextprotocol/server-filesystem", "."]
                env:
                  LOG_LEVEL: debug
                  API_KEY: ${FILES_KEY}
                timeout_seconds: 30
                folders: ['{{folder}}']
                network: true
              github:
                url: https://api.example.com/mcp/
                headers:
                  Authorization: Bearer ${GITHUB_TOKEN}
            """);

        var scan = Scan();

        Assert.Empty(scan.Problems);
        var files = scan.Servers[0];
        Assert.Equal(("files", "Reads and writes files", "npx", 30), (files.Name, files.Description, files.Command, files.TimeoutSeconds));
        Assert.True(files.IsLocal);
        Assert.Equal(["-y", "@modelcontextprotocol/server-filesystem", "."], files.Arguments);
        Assert.Equal("${FILES_KEY}", files.Environment["API_KEY"]);
        Assert.Equal([folder], files.Folders);
        Assert.True(files.Network);
        var github = scan.Servers[1];
        Assert.False(github.IsLocal);
        Assert.Equal(("https://api.example.com/mcp/", McpConfig.DefaultSeconds), (github.Url!.ToString(), github.TimeoutSeconds));
        Assert.Equal("Bearer ${GITHUB_TOKEN}", github.Headers["Authorization"]);
        Assert.Empty(github.Folders ?? []);
        Assert.False(github.Network);
    }

    [Fact]
    public void A_server_is_changed_in_a_file_with_lines_that_hold_only_spaces()
    {
        Put("servers:\n  first:\n    command: one\n  \n  second:\n    command: two\n  \n    args: [a]\n");

        McpConfig.Save(_home.Paths, null, "second", new McpServerEntry(Command: "three"), create: false);

        Assert.Equal(["one", "three"], Scan().Servers.OrderBy(server => server.Name).Select(server => server.Command));
    }

    [Fact]
    public void There_is_nothing_to_read_without_a_file_or_with_a_file_that_names_no_server()
    {
        Assert.Empty(Scan().Servers);
        Put("# Nothing yet.\n");

        var scan = Scan();

        Assert.Empty(scan.Servers);
        Assert.Empty(scan.Problems);
    }

    [Fact]
    public void A_server_inside_a_space_takes_the_place_of_one_of_that_name_and_other_spaces_are_not_seen()
    {
        Put("servers:\n  shared:\n    command: one\n  only-global:\n    command: two\n");
        Put("servers:\n  shared:\n    command: three\n  only-billing:\n    command: four\n", "billing");
        Put("servers:\n  archived:\n    command: five\n", "archive");

        var inside = Scan("billing").Servers.ToDictionary(server => server.Name);

        Assert.Equal(["shared", "only-global", "only-billing"], inside.Keys);
        Assert.Equal(("three", "billing"), (inside["shared"].Command, inside["shared"].Space));
        Assert.Null(inside["only-global"].Space);
        Assert.Equal(["shared", "only-global"], Scan().Servers.Select(server => server.Name));
        Assert.Equal(
            ["shared:", "only-global:", "archived:archive", "shared:billing", "only-billing:billing"],
            McpConfig.ScanAll(_home.Paths).Servers.Select(server => $"{server.Name}:{server.Space}"));
    }

    [Theory]
    [InlineData("no fields", "  broken:\n", "needs a command or a url")]
    [InlineData("neither", "  broken:\n    description: x\n", "needs a command")]
    [InlineData("both", "  broken:\n    command: a\n    url: https://example.com/mcp\n", "both a command and a url")]
    [InlineData("a name with a capital", "  Broken:\n    command: a\n", "starts with a lowercase letter")]
    [InlineData("an underscore in the name", "  my_server:\n    command: a\n", "starts with a lowercase letter")]
    [InlineData("a name that is too long", "  aaaaaaaaaaaaaaaaaaaaaaaaa:\n    command: a\n", "at most 24")]
    [InlineData("a blank command", "  broken:\n    command: \"  \"\n", "command must be the name of a program")]
    [InlineData("headers on a program", "  broken:\n    command: a\n    headers:\n      X-Key: v\n", "A program is given env")]
    [InlineData("a secret in an argument", "  broken:\n    command: a\n    args: [\"--key=${MY_KEY}\"]\n", "cannot name a secret")]
    [InlineData("a bad variable name", "  broken:\n    command: a\n    env:\n      \"1BAD\": x\n", "env has 1BAD, which is not a valid name")]
    [InlineData("a secret in the second argument", "  broken:\n    command: a\n    args: [fine, \"--key=${MY_KEY}\"]\n", "cannot name a secret")]
    [InlineData("a zero character in the second argument", "  broken:\n    command: a\n    args: [fine, \"a\\0b\"]\n", "args must be text")]
    [InlineData("a line break in a value", "  broken:\n    command: a\n    env:\n      KEY: \"a\\nb\"\n", "text on one line")]
    [InlineData("one of Enkidu's own secrets", "  broken:\n    command: a\n    env:\n      KEY: ${ENKIDU_API_TOKEN}\n", "one of Enkidu's own")]
    [InlineData("the key to the model", "  broken:\n    command: a\n    env:\n      KEY: ${OPENROUTER_API_KEY}\n", "one of Enkidu's own")]
    [InlineData("the token of the Telegram bot", "  broken:\n    command: a\n    env:\n      KEY: ${ENKIDU_TELEGRAM_TOKEN}\n", "one of Enkidu's own")]
    [InlineData("plain http to another computer", "  broken:\n    url: http://example.com/mcp\n", "https address")]
    [InlineData("an address that is not one", "  broken:\n    url: not an address\n", "https address")]
    [InlineData("a password in the address", "  broken:\n    url: https://user:pw@example.com/mcp\n", "cannot hold a name and password")]
    [InlineData("env on a server at an address", "  broken:\n    url: https://example.com/mcp\n    env:\n      A: b\n", "belong to a server with a command")]
    [InlineData("a bad header name", "  broken:\n    url: https://example.com/mcp\n    headers:\n      \"Bad Name\": x\n", "headers has Bad Name, which is not a valid name")]
    [InlineData("a folder that is not a full path", "  broken:\n    command: a\n    folders: [docs]\n", "folders must be full paths")]
    [InlineData("network on a server at an address", "  broken:\n    url: https://example.com/mcp\n    network: true\n", "belong to a server with a command, which they confine")]
    [InlineData("a limit of zero", "  broken:\n    command: a\n    timeout_seconds: 0\n", "from 1 to 600")]
    [InlineData("a limit that is too long", "  broken:\n    command: a\n    timeout_seconds: 601\n", "from 1 to 600")]
    [InlineData("sign_in on a server at an address", "  broken:\n    url: https://example.com/mcp\n    sign_in: true\n", "belong to a server with a command")]
    [InlineData("sign_in with a browser that keeps a profile", "  broken:\n    command: a\n    args: [--headless]\n    sign_in: true\n", "needs --isolated in args")]
    [InlineData("sign_in with no folder named for what it writes", "  broken:\n    command: a\n    args: [--isolated]\n    sign_in: true\n", "needs --output-dir with a full path")]
    [InlineData("sign_in with an output folder that is not a full path", "  broken:\n    command: a\n    args: [--isolated, --output-dir, out]\n    sign_in: true\n", "needs --output-dir with a full path")]
    public void A_server_that_is_wrong_is_left_out_with_the_reason_and_the_others_are_kept(string _, string entry, string reason)
    {
        Put($"servers:\n  fine:\n    command: ok\n{entry}");

        var scan = Scan();

        Assert.Equal("fine", Assert.Single(scan.Servers).Name);
        var problem = Assert.Single(scan.Problems);
        Assert.StartsWith("mcp.yaml: ", problem.Source);
        Assert.Contains(reason, problem.Reason);
    }

    [Fact]
    public void A_server_marked_for_sign_in_is_read_as_such_and_any_other_is_not()
    {
        Directory.CreateDirectory(_home.Paths.Home);
        var output = Path.Combine(_home.Paths.Home, "files", ".browser");
        File.WriteAllText(
            _home.Paths.McpFile,
            $"servers:\n  browser:\n    command: a\n    args: [--headless, --isolated, --output-dir, '{output}']\n    sign_in: true\n"
            + $"  joined:\n    command: a\n    args: [--isolated, '--output-dir={output}']\n    sign_in: true\n  other:\n    command: a\n");

        var scan = McpConfig.Scan(_home.Paths, null);

        Assert.Empty(scan.Problems);
        Assert.Equal(
            [("browser", true, output), ("joined", true, output), ("other", false, null)],
            scan.Servers.Select(server => (server.Name, server.SignIn, server.OutputDirectory)).Order());
    }

    [Fact]
    public void Limits_are_inclusive()
    {
        Put(
            $"servers:\n  longest:\n    command: a\n    timeout_seconds: 600\n    description: {new string('d', 200)}\n"
            + "  shortest:\n    command: a\n    timeout_seconds: 1\n"
            + "  http-here:\n    url: http://127.0.0.1:9000/mcp\n"
            + $"  {new string('a', 24)}:\n    command: a\n");

        var scan = Scan();

        Assert.Empty(scan.Problems);
        Assert.Equal(4, scan.Servers.Count);
        Assert.Equal(600, scan.Servers[0].TimeoutSeconds);
        Assert.Equal(200, scan.Servers[0].Description.Length);
        Assert.Equal(1, scan.Servers[1].TimeoutSeconds);
    }

    [Fact]
    public void A_server_without_a_description_has_an_empty_one()
    {
        Put("servers:\n  bare:\n    command: a\n");

        Assert.Equal("", Assert.Single(Scan().Servers).Description);
    }

    [Fact]
    public void A_description_that_is_too_long_is_refused_and_one_over_several_lines_is_made_one()
    {
        Put($"servers:\n  long:\n    command: a\n    description: {new string('d', 201)}\n  folded:\n    command: a\n    description: |\n      Two\n      lines\n");

        var scan = Scan();

        Assert.Equal("Two lines", Assert.Single(scan.Servers).Description);
        Assert.Contains("longer than 200", Assert.Single(scan.Problems).Reason);
    }

    [Theory]
    [InlineData("servers: [a, b]\n", "mcp.yaml")]
    [InlineData("servers:\n  a: [unclosed\n", "mcp.yaml")]
    [InlineData("servers:\n  a:\n    command: x\n    comand: typo\n", "mcp.yaml")]
    [InlineData("servers:\n  a:\n    command: x\n  a:\n    command: y\n", "mcp.yaml")]
    public void A_file_that_cannot_be_read_is_one_problem_naming_it(string yaml, string source)
    {
        Put(yaml);

        var scan = Scan();

        Assert.Empty(scan.Servers);
        Assert.Equal(source, Assert.Single(scan.Problems).Source);
    }

    [Fact]
    public void A_problem_in_a_space_is_named_with_its_file()
    {
        Put("servers:\n  broken:\n    description: x\n", "billing");

        Assert.Equal("spaces/billing/mcp.yaml: broken", Assert.Single(Scan("billing").Problems).Source);
    }

    [Fact]
    public void Secrets_in_a_value_are_replaced_and_a_missing_one_is_said()
    {
        Directory.CreateDirectory(_home.Paths.ConfigDirectory);
        File.WriteAllText(_home.Paths.SecretsFile, "GITHUB_TOKEN=ghp_value\n");
        // Only secrets.env counts: its values are the ones removed from what the model is told.
        var secrets = new Secrets(_home.Paths, name => name == "ELSEWHERE" ? "set_outside" : null);

        Assert.Throws<ToolException>(() => McpConfig.Expand("${ELSEWHERE}", secrets));
        Assert.Equal("Bearer ghp_value and ghp_value", McpConfig.Expand("Bearer ${GITHUB_TOKEN} and ${GITHUB_TOKEN}", secrets));
        Assert.Equal("no secret", McpConfig.Expand("no secret", secrets));
        var missing = Assert.Throws<ToolException>(() => McpConfig.Expand("${NOT_SET}", secrets));
        Assert.Contains("needs the secret NOT_SET, which is not set", missing.Message);
    }

    [Fact]
    public void An_agent_is_given_a_server_by_name_and_every_server_there_is_can_be_named()
    {
        Put("servers:\n  one:\n    command: a\n");
        Put("servers:\n  two:\n    command: a\n  one:\n    command: b\n", "billing");

        Assert.Equal(["one__*", "two__*"], McpConfig.AgentNames(_home.Paths));
        Assert.Contains("two__*", new KnownTools(_home.Paths, ["shell"]));
    }
}
