using Enkidu.Client;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>What the start menu came to.</summary>
internal abstract record StartChoice
{
    /// <summary>A chat that is new, with the space and the agent chosen for it, if any.</summary>
    internal sealed record NewChat(SpaceInfo? Space = null, AgentInfo? Agent = null) : StartChoice;

    internal sealed record Resume(Guid Id) : StartChoice;

    /// <summary>A command to run in place of a chat, as the words after <c>enkidu</c>.</summary>
    internal sealed record Run(string[] Arguments) : StartChoice;

    internal sealed record Quit : StartChoice;
}

/// <summary>
/// The first screen when enkidu is started at a terminal: a way into a new chat or an earlier one, and the commands
/// that are not chats, so that none of it has to be remembered. Esc steps back, and leaves from the first list.
/// </summary>
internal static class StartMenu
{
    private const int RecentChats = 10;

    // What the menu runs for the entries that are not chats. Each lists what it names and needs nothing more.
    private static readonly (string Command, string Label)[] More =
    [
        ("usage", "Usage  What the model calls have cost"),
        ("models", "Models  The models a chat can use, with prices"),
        ("tasks", "Tasks  Work that runs on its own, and when it runs next"),
        ("approvals", "Approvals  What is waiting for your answer"),
        ("agents", "Agents  The agents a chat can be had with"),
        ("spaces", "Spaces  Places with their own notes, skills and folder"),
        ("providers", "Providers  Which model providers have a key set"),
        ("chats list", "Chats  The list of chats, with their ids"),
        ("files", "Files  What agents made, and your files folders"),
        ("knowledge", "Knowledge  Documents agents can read"),
        ("tools", "Tools  The custom tools you wrote"),
        ("mcp", "MCP servers  The ones you connected"),
        ("status", "Status  The running service"),
    ];

    /// <summary>
    /// Runs a session, which is the screen with its menu and the chat that follows it, and when the session ends having
    /// picked a command, runs that, waits for a key, and starts the session again with its banner already shown.
    /// </summary>
    /// <param name="session">Takes whether it is the first, and gives the command to run, or null when it is over.</param>
    public static async Task LoopAsync(Func<bool, Task<string[]?>> session, Func<string[], Task> run, Action waitForKey)
    {
        var first = true;
        while (await session(first) is { } command)
        {
            await run(command);
            waitForKey();
            first = false;
        }
    }

    /// <summary>Shows the menu until something is chosen.</summary>
    public static async Task<StartChoice> RunAsync(ServiceClient service, ChooseEntry choose, CancellationToken cancellationToken)
    {
        while (true)
        {
            var recent = await service.ListConversationsAsync(ArchiveFilters.Exclude, query: null, RecentChats, cancellationToken);
            var spaces = (await service.ListSpacesAsync(cancellationToken)).Items;
            var agents = (await service.ListAgentsAsync(cancellationToken)).Items.Where(agent => !agent.Orchestrator).ToList();

            var entries = new List<(string Label, Func<Task<StartChoice?>> Pick)>
            {
                ("New chat  Start one in this folder", () => Task.FromResult<StartChoice?>(new StartChoice.NewChat())),
            };
            if (recent.Count > 0)
            {
                entries.Add(("Continue a chat  Pick up where you left off", () => ContinueAsync(recent, service.Zone, choose, cancellationToken)));
            }

            if (spaces.Count > 0)
            {
                entries.Add(("New chat in a space  Its own notes, skills and folder", () => SpaceAsync(spaces, choose, cancellationToken)));
            }

            if (agents.Count > 0)
            {
                entries.Add(("New chat with an agent  One of your own agents", () => AgentAsync(agents, choose, cancellationToken)));
            }

            entries.Add(("More  Usage, models, tasks, approvals and the rest", () => MoreAsync(choose, cancellationToken)));
            entries.Add(("Quit", () => Task.FromResult<StartChoice?>(new StartChoice.Quit())));

            var picked = await choose("What would you like to do?", [.. entries.Select(entry => entry.Label)], cancellationToken);
            if (picked < 0)
            {
                return new StartChoice.Quit();
            }

            if (await entries[picked].Pick() is { } choice)
            {
                return choice;
            }
        }
    }

    private static async Task<StartChoice?> ContinueAsync(IReadOnlyList<ConversationSummary> recent, TimeZoneInfo zone, ChooseEntry choose, CancellationToken cancellationToken)
    {
        var picked = await choose("Carry on with which chat?", [.. recent.Select(chat => ChatListing.Lines([chat], zone).First())], cancellationToken);
        return picked < 0 ? null : new StartChoice.Resume(recent[picked].Id);
    }

    private static async Task<StartChoice?> SpaceAsync(IReadOnlyList<SpaceInfo> spaces, ChooseEntry choose, CancellationToken cancellationToken)
    {
        var picked = await choose("Start a new chat in which space?", [.. spaces.Select(space => $"{space.Name}  {space.Description}")], cancellationToken);
        return picked < 0 ? null : new StartChoice.NewChat(Space: spaces[picked]);
    }

    private static async Task<StartChoice?> AgentAsync(IReadOnlyList<AgentInfo> agents, ChooseEntry choose, CancellationToken cancellationToken)
    {
        var picked = await choose("Start a new chat with which agent?", [.. agents.Select(agent => $"{agent.Name}  {agent.Description}")], cancellationToken);
        return picked < 0 ? null : new StartChoice.NewChat(Agent: agents[picked]);
    }

    private static async Task<StartChoice?> MoreAsync(ChooseEntry choose, CancellationToken cancellationToken)
    {
        var picked = await choose("Show which?", [.. More.Select(entry => entry.Label)], cancellationToken);
        return picked < 0 ? null : new StartChoice.Run(More[picked].Command.Split(' '));
    }
}
