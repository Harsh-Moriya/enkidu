using System.Text.Json;
using Enkidu.Core.CustomTools;

namespace Enkidu.Core.Tests;

public sealed class CustomToolLibraryTests : IDisposable
{
    private static readonly string[] Reserved = ["shell", "read_file"];

    private readonly TemporaryHome _home = new();

    public void Dispose() => _home.Dispose();

    private void Put(string name, string text, string? space = null)
    {
        var folder = Path.Combine(_home.Paths.ToolsDirectoryOf(space), name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "TOOL.md"), text);
    }

    private static string Tool(string name, string fields = "command: [python, lookup.py]\n", string description = "Finds an invoice.") =>
        $"---\nname: {name}\ndescription: {description}\n{fields}---\nNotes for people.\n";

    private CustomToolScan Scan(string? space = null) => CustomToolLibrary.Scan(_home.Paths, space, Reserved);

    [Fact]
    public void A_tool_is_read_with_its_command_parameters_secrets_and_limit()
    {
        Put(
            "lookup-invoice",
            Tool(
                "lookup-invoice",
                """
                command: [python, lookup.py, "--quiet"]
                parameters:
                  type: object
                  properties:
                    number: { type: string, description: The number. }
                    limit: { type: integer, minimum: 1, maximum: 50 }
                    strict: { type: boolean, default: true }
                  required: [number]
                secrets: [INVOICE_API_KEY]
                timeout_seconds: 30
                network: true

                """));

        var scan = Scan();

        var tool = Assert.Single(scan.Tools);
        Assert.Empty(scan.Problems);
        Assert.Equal(("lookup-invoice", "Finds an invoice.", 30), (tool.Name, tool.Description, tool.TimeoutSeconds));
        Assert.Equal(["python", "lookup.py", "--quiet"], tool.Command);
        Assert.Equal(["INVOICE_API_KEY"], tool.Secrets);
        Assert.True(tool.Network);
        Assert.Null(tool.Space);
        Assert.Equal(Path.Combine(_home.Paths.ToolsDirectory, "lookup-invoice"), tool.Folder);
        // Plain values keep their kind, so that a model is told a number is a number.
        Assert.Equal(
            """{"type":"object","properties":{"number":{"type":"string","description":"The number."},"limit":{"type":"integer","minimum":1,"maximum":50},"strict":{"type":"boolean","default":true}},"required":["number"]}""",
            JsonSerializer.Serialize(tool.Parameters));
    }

    [Theory]
    [InlineData("True", true)]
    [InlineData("FALSE", false)]
    public void The_network_field_is_a_boolean_in_any_case(string written, bool expected)
    {
        Put("online", Tool("online", $"command: [a]\nnetwork: {written}\n"));

        var tool = Assert.Single(Scan().Tools);

        Assert.Equal(expected, tool.Network);
    }

    [Fact]
    public void A_tool_that_gives_no_parameters_takes_none_and_gets_the_default_time()
    {
        Put("ping", Tool("ping"));

        var tool = Assert.Single(Scan().Tools);

        Assert.Equal("""{"type":"object","properties":{}}""", JsonSerializer.Serialize(tool.Parameters));
        Assert.Equal((60, 0), (tool.TimeoutSeconds, tool.Secrets.Count));
    }

    [Fact]
    public void A_tool_of_a_space_works_in_that_space_only_and_takes_the_place_of_a_global_one_of_its_name()
    {
        Put("shared", Tool("shared", description: "Global."));
        Put("only-global", Tool("only-global"));
        Put("shared", Tool("shared", description: "Billing's."), space: "billing");
        Put("only-billing", Tool("only-billing"), space: "billing");
        Put("archived", Tool("archived"), space: "archive");

        Assert.Equal(["only-global", "shared"], Scan().Tools.Select(tool => tool.Name));
        var inside = Scan("billing").Tools;
        Assert.Equal(["only-billing", "only-global", "shared"], inside.Select(tool => tool.Name));
        Assert.Equal(("Billing's.", "billing"), (inside[2].Description, inside[2].Space));
        Assert.DoesNotContain(Scan("jobs").Tools, tool => tool.Space is not null);
        Assert.Equal(
            ["only-global:", "shared:", "archived:archive", "only-billing:billing", "shared:billing"],
            CustomToolLibrary.ScanAll(_home.Paths, Reserved).Tools.Select(tool => $"{tool.Name}:{tool.Space}"));
        Assert.Equal(["only-global", "shared", "archived", "only-billing"], CustomToolLibrary.Names(_home.Paths));
    }

    [Theory]
    [InlineData("no front matter", "Starts with a heading.", "must start with a ---")]
    [InlineData("mismatch", "---\nname: other\ndescription: x\ncommand: [a]\n---\n", "must be the same as the folder's")]
    [InlineData("shell", "---\nname: shell\ndescription: x\ncommand: [a]\n---\n", "the name of a tool Enkidu has itself")]
    [InlineData("Bad_Name", "---\nname: Bad_Name\ndescription: x\ncommand: [a]\n---\n", "lowercase letters")]
    [InlineData("nodescription", "---\nname: nodescription\ncommand: [a]\n---\n", "no description")]
    [InlineData("nocommand", "---\nname: nocommand\ndescription: x\n---\n", "command must be a list")]
    [InlineData("stringcommand", "---\nname: stringcommand\ndescription: x\ncommand: python lookup.py\n---\n", "command must be a list")]
    [InlineData("emptycommand", "---\nname: emptycommand\ndescription: x\ncommand: []\n---\n", "command must be a list")]
    [InlineData("escapes", "---\nname: escapes\ndescription: x\ncommand: [../elsewhere/run.sh]\n---\n", "outside the tool's folder")]
    [InlineData("badtime", "---\nname: badtime\ndescription: x\ncommand: [a]\ntimeout_seconds: 601\n---\n", "from 1 to 600")]
    [InlineData("texttime", "---\nname: texttime\ndescription: x\ncommand: [a]\ntimeout_seconds: soon\n---\n", "from 1 to 600")]
    [InlineData("apikey", "---\nname: apikey\ndescription: x\ncommand: [a]\nsecrets: [ENKIDU_API_TOKEN]\n---\n", "ENKIDU_API_TOKEN cannot be given")]
    [InlineData("openrouter", "---\nname: openrouter\ndescription: x\ncommand: [a]\nsecrets: [OPENROUTER_API_KEY]\n---\n", "OPENROUTER_API_KEY cannot be given")]
    [InlineData("telegram", "---\nname: telegram\ndescription: x\ncommand: [a]\nsecrets: [ENKIDU_TELEGRAM_TOKEN]\n---\n", "ENKIDU_TELEGRAM_TOKEN cannot be given")]
    [InlineData("oddsecret", "---\nname: oddsecret\ndescription: x\ncommand: [a]\nsecrets: [\"A B\"]\n---\n", "A B cannot be given")]
    [InlineData("scalarsecrets", "---\nname: scalarsecrets\ndescription: x\ncommand: [a]\nsecrets: KEY\n---\n", "secrets must be a list")]
    [InlineData("notobject", "---\nname: notobject\ndescription: x\ncommand: [a]\nparameters: [a]\n---\n", "parameters must be a JSON schema")]
    [InlineData("wrongtype", "---\nname: wrongtype\ndescription: x\ncommand: [a]\nparameters:\n  type: string\n---\n", "needs type: object")]
    [InlineData("notyaml", "---\nname: [unclosed\n---\n", "not valid YAML")]
    [InlineData("listfront", "---\n- a\n---\n", "must be a list of fields")]
    [InlineData("noname", "---\ndescription: x\ncommand: [a]\n---\n", "has no name")]
    [InlineData("emptyarg", "---\nname: emptyarg\ndescription: x\ncommand: [a, \"\"]\n---\n", "command must be a list")]
    [InlineData("nulchar", "---\nname: nulchar\ndescription: x\ncommand: [\"a\\u0000b\"]\n---\n", "command must be a list")]
    [InlineData("notype", "---\nname: notype\ndescription: x\ncommand: [a]\nparameters:\n  properties: {}\n---\n", "needs type: object")]
    [InlineData("badnetwork", "---\nname: badnetwork\ndescription: x\ncommand: [a]\nnetwork: yes\n---\n", "network must be true or false")]
    [InlineData("digitsecret", "---\nname: digitsecret\ndescription: x\ncommand: [a]\nsecrets: [1ST_KEY]\n---\n", "1ST_KEY cannot be given")]
    public void A_file_that_cannot_be_a_tool_is_reported_and_the_others_still_work(string folder, string text, string reason)
    {
        Put(folder, text);
        Put("fine", Tool("fine"));

        var scan = Scan();

        Assert.Equal(["fine"], scan.Tools.Select(tool => tool.Name));
        var problem = Assert.Single(scan.Problems);
        Assert.Equal(folder, problem.Folder);
        Assert.Contains(reason, problem.Reason);
    }

    [Fact]
    public void Limits_are_inclusive_and_what_is_allowed_inside_them_is_accepted()
    {
        Put("longest", Tool("longest", description: new string('d', 1024)));
        Put("toolong", Tool("toolong", description: new string('d', 1025)));
        Put("slowest", Tool("slowest", "command: [sub/run.sh]\ntimeout_seconds: 600\nsecrets: [_PRIVATE_KEY]\nnetwork: false\n"));

        var scan = Scan();

        Assert.Equal(["longest", "slowest"], scan.Tools.Select(tool => tool.Name));
        Assert.Equal(600, scan.Tools[1].TimeoutSeconds);
        Assert.Equal(["_PRIVATE_KEY"], scan.Tools[1].Secrets);
        Assert.False(scan.Tools[1].Network);
        Assert.Equal("toolong", Assert.Single(scan.Problems).Folder);
        Assert.Contains("longer than 1024", scan.Problems[0].Reason);
    }

    [Fact]
    public void Parameters_that_are_too_long_are_refused()
    {
        Put("wide", Tool("wide", $"command: [a]\nparameters:\n  type: object\n  note: {new string('n', 20_001)}\n"));

        Assert.Contains("longer than 20000", Assert.Single(Scan().Problems).Reason);
    }

    [Fact]
    public void Plain_values_in_parameters_keep_their_kind_and_quoted_ones_stay_text()
    {
        Put(
            "kinds",
            Tool("kinds", "command: [a]\nparameters:\n  type: object\n  empty:\n  tilde: ~\n  word: null\n  count: 3\n  ratio: 1.5\n  flag: false\n  quoted: \"5\"\n  text: hello\n"));

        var tool = Assert.Single(Scan().Tools);

        Assert.Equal(
            """{"type":"object","empty":null,"tilde":null,"word":null,"count":3,"ratio":1.5,"flag":false,"quoted":"5","text":"hello"}""",
            JsonSerializer.Serialize(tool.Parameters));
    }

    [Fact]
    public void A_problem_in_a_space_is_named_with_the_space()
    {
        Put("broken", "no", space: "billing");

        Assert.Empty(Scan().Problems);
        Assert.Equal("billing:broken", Assert.Single(Scan("billing").Problems).Folder);
    }

    [Fact]
    public void A_folder_without_a_TOOL_md_is_not_a_tool_and_is_left_alone()
    {
        Directory.CreateDirectory(Path.Combine(_home.Paths.ToolsDirectory, "notes"));

        var scan = Scan();

        Assert.Empty(scan.Tools);
        Assert.Empty(scan.Problems);
        Assert.Empty(CustomToolLibrary.Names(_home.Paths));
    }

    [Fact]
    public void A_cmd_file_is_refused_on_windows_where_its_arguments_could_be_taken_for_commands()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows runs .cmd files through a command interpreter.");
        Put("shim", Tool("shim", "command: [npx.cmd, run]\n"));

        Assert.Contains("cannot be run directly", Assert.Single(Scan().Problems).Reason);
    }

    [Fact]
    public void Known_tools_are_Enkidus_own_and_the_custom_ones_there_are_now()
    {
        var known = new KnownTools(_home.Paths, ["shell"]);
        Assert.Equal(["shell"], known);

        Put("lookup-invoice", Tool("lookup-invoice"), space: "billing");

        Assert.Equal(["shell", "lookup-invoice"], known);
        Assert.Equal(2, known.Count);
    }

    [Fact]
    public void A_folder_that_is_not_what_was_read_when_it_is_copied_is_not_installed()
    {
        var draft = Directory.CreateDirectory(Path.Combine(_home.Paths.FilesDirectory, "say")).FullName;
        File.WriteAllText(Path.Combine(draft, "run.sh"), "echo one");
        var read = ToolFolder.Read(draft).Folder!.Hash;
        File.WriteAllText(Path.Combine(draft, "run.sh"), "echo two");
        var folder = Path.Combine(_home.Paths.ToolsDirectory, "say");
        var staging = Path.Combine(_home.Paths.StateDirectory, "tool-install");

        var installed = CustomToolFiles.Install(draft, folder, staging, read, Path.Combine(_home.Paths.Home, "removed", "say"));

        Assert.False(installed);
        Assert.False(Directory.Exists(folder));
        Assert.False(Directory.Exists(staging));
    }
}
