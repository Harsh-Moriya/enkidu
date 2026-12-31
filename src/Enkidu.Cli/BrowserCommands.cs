using System.CommandLine;

namespace Enkidu.Cli;

/// <summary><c>enkidu browser</c>: the browser the agent reads and clicks through.</summary>
internal static class BrowserCommands
{
    public static Command Create(Installation installation, Func<TextWriter> openOutput)
    {
        var on = new Command("on", "Give the agent a browser, once Node.js, Chrome and Playwright's MCP server are installed (Linux).");
        on.SetAction(_ =>
        {
            CliApp.RefuseRemote(installation, "browser on");
            var outcome = (installation.BrowserOn ?? throw new ServiceException(
                "`enkidu browser on` sets up the browser on Linux. On this computer, follow the README's \"A browser\"."))();
            var output = openOutput();
            output.WriteLine(outcome.Server
                ? "Added a browser to mcp.yaml. It applies from your next message."
                : "mcp.yaml already has a server named browser, which was left as it is.");
            if (outcome.Rules)
            {
                output.WriteLine("Looking at an open page runs without asking. Opening a page, clicking and typing are asked about.");
            }

            if (!outcome.Installed)
            {
                output.WriteLine(
                    "playwright-mcp was not found. Install it, with Node.js and Chrome, as an administrator: "
                    + "curl -fsSL https://github.com/Harsh-Moriya/enkidu/releases/latest/download/browser-setup.sh | sudo sh");
            }

            return 0;
        });
        return new Command("browser", "Let the agent use a web browser.") { on };
    }
}
