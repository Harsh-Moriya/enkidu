using System.CommandLine;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>The commands that create and change spaces and agents, under <c>enkidu spaces</c> and <c>enkidu agents</c>.</summary>
internal static class TeamCommands
{
    /// <param name="group">The command to hang them on.</param>
    /// <param name="installation">Where the service is.</param>
    /// <param name="agents">Whether they are the commands for agents, or for spaces.</param>
    /// <param name="openOutput">Gives where to write.</param>
    public static void Add(Command group, Installation installation, bool agents, Func<TextWriter> openOutput)
    {
        var what = agents ? "agent" : "space";
        string Address(string name) => agents ? ApiV1.Agent(name) : ApiV1.Space(name);

        var newName = NameArgument(agents ? "Its name; space:name for an agent of a space." : "Its name.");
        var create = new Command("new", $"Create {(agents ? "an agent" : "a space")}.") { newName };
        var createFields = Fields(create, installation, agents, creating: true);
        create.SetAction((result, _) => RunAsync(service => service.ChangeDefinitionAsync(
            HttpMethod.Post,
            agents ? ApiV1.Agents : ApiV1.Spaces,
            createFields(result) with { Name = result.GetValue(newName) },
            CancellationToken.None)));

        var editName = NameArgument($"The {what} to change.");
        var edit = new Command("edit", $"Change what {(agents ? "an agent" : "a space")}'s file says. Only what you name changes.") { editName };
        var editFields = Fields(edit, installation, agents, creating: false);
        edit.SetAction((result, _) => RunAsync(service => service.ChangeDefinitionAsync(
            HttpMethod.Patch, Address(result.GetValue(editName)!), editFields(result), CancellationToken.None)));

        var oldName = NameArgument($"The {what} to rename.");
        var renamed = new Argument<string>("new-name") { Description = "What it is to be called." };
        var rename = new Command("rename", $"Rename {(agents ? "an agent" : "a space")}. Its chats stay with it.") { oldName, renamed };
        rename.SetAction((result, _) => RunAsync(service => service.ChangeDefinitionAsync(
            HttpMethod.Patch, Address(result.GetValue(oldName)!), new DefinitionChange(result.GetValue(renamed)), CancellationToken.None)));

        var removeName = NameArgument($"The {what} to remove.");
        var yes = new Option<bool>("--yes") { Description = "Remove without asking." };
        var remove = new Command("remove", $"Take {(agents ? "an agent" : "a space")} away. Its folder is moved into removed/, not deleted.") { removeName, yes };
        remove.SetAction(async (result, _) =>
        {
            var name = result.GetValue(removeName)!;
            if (!result.GetValue(yes) && !await ConfirmRemovalAsync(what, name, "folder", openOutput()))
            {
                return 1;
            }

            return await RunAsync(service => service.ChangeDefinitionAsync(HttpMethod.Delete, Address(name), null, CancellationToken.None));
        });

        group.Subcommands.Add(create);
        group.Subcommands.Add(edit);
        group.Subcommands.Add(rename);
        group.Subcommands.Add(remove);

        async Task<int> RunAsync(Func<ServiceClient, Task<string>> change)
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var said = await change(service);
            var output = openOutput();
            foreach (var line in said.Split('\n'))
            {
                await output.WriteLineAsync(TerminalText.Clean(line));
            }

            return 0;
        }
    }

    /// <summary>Asks whether to remove, unless there is no one to ask.</summary>
    /// <exception cref="ServiceException">Nobody can be asked.</exception>
    public static async Task<bool> ConfirmRemovalAsync(string what, string name, string kept, TextWriter output)
    {
        if (Console.IsInputRedirected)
        {
            throw new ServiceException("Removing asks first, and there is no one to ask. Add --yes to remove anyway.");
        }

        await output.WriteAsync($"Remove the {what} {TerminalText.Clean(name)}? Its {kept} is kept in removed/. [y/N] ");
        if (Console.ReadLine()?.Trim().ToLowerInvariant() is "y" or "yes")
        {
            return true;
        }

        await output.WriteLineAsync("Not removed.");
        return false;
    }

    public static Argument<string> NameArgument(string description) => new("name") { Description = description };

    // Adds the options for the fields of a file, and returns what reads them back as the change they ask for.
    private static Func<ParseResult, DefinitionChange> Fields(Command command, Installation installation, bool agent, bool creating)
    {
        Option<string?> Text(string name, string description)
        {
            var option = new Option<string?>(name) { Description = description };
            command.Options.Add(option);
            return option;
        }

        var description = Text("--description", "What it is for, on one line.");
        description.Required = creating;
        var instructions = Text("--instructions", "Its instructions, in place of any it has.");
        var lead = agent ? null : Text("--lead", "The agent that answers the space's chats.");
        var folder = agent ? null : Text("--folder", "The folder the space's chats work in.");
        var model = agent ? Text("--model", "Its model, as provider:model.") : null;
        var reasoning = agent ? Text("--reasoning", "Its reasoning level.") : null;
        var tools = agent ? Text("--tools", "The tools it has, separated by commas; \"\" leaves it only those every agent has.") : null;
        var delegatesTo = agent ? Text("--delegates-to", "The agents it may hand work to, separated by commas.") : null;
        var delegatesToSpaces = agent ? Text("--delegates-to-spaces", "The spaces it may hand work to, separated by commas.") : null;
        Option<string[]>? unset = null;
        if (!creating)
        {
            unset = new Option<string[]>("--unset")
            {
                Description = agent
                    ? "Take a setting out: model, reasoning, tools, delegates-to or delegates-to-spaces. May be repeated."
                    : "Take a setting out: lead or folder. May be repeated.",
            };
            command.Options.Add(unset);
        }

        return result =>
        {
            string? Value(Option<string?>? option) => option is null ? null : result.GetValue(option);
            string[]? Listed(Option<string?>? option) =>
                Value(option)?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var removed = unset is null ? null : result.GetValue(unset);
            return new DefinitionChange(
                Description: Value(description),
                Instructions: Value(instructions),
                Lead: Value(lead),
                // Meant from where the command is typed, not from where the service runs, unless that is another computer.
                WorkingFolder: Value(folder) is { Length: > 0 } path && installation.Remote is null ? Path.GetFullPath(path) : Value(folder),
                Model: Value(model),
                Reasoning: Value(reasoning),
                Tools: Listed(tools),
                DelegatesTo: Listed(delegatesTo),
                DelegatesToSpaces: Listed(delegatesToSpaces),
                // Named as the options are, and sent as the file names them.
                Unset: removed is { Length: > 0 } ? [.. removed.Select(field => field == "folder" ? "working_folder" : field.Replace('-', '_'))] : null);
        };
    }
}
