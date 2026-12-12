using System.CommandLine;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>The commands that create and change tasks, under <c>enkidu tasks</c>.</summary>
internal static class TaskCommands
{
    /// <param name="group">The command to hang them on.</param>
    /// <param name="installation">Where the service is.</param>
    /// <param name="openOutput">Gives where to write.</param>
    public static void Add(Command group, Installation installation, Func<TextWriter> openOutput)
    {
        var newName = TeamCommands.NameArgument("Its name; space:name for a task of a space.");
        var add = new Command("add", "Add a task. It is held until you release it, unless you add --release.") { newName };
        var addFields = Fields(add, adding: true);
        var release = new Option<bool>("--release") { Description = "Start it released: it runs at once if it has no time, and otherwise at its time." };
        add.Options.Add(release);
        add.SetAction((result, _) => RunAsync(service => service.ChangeTaskAsync(
            HttpMethod.Post,
            ApiV1.Tasks,
            addFields(result) with { Name = result.GetValue(newName), Released = result.GetValue(release) },
            CancellationToken.None)));

        var editName = TeamCommands.NameArgument("The task to change.");
        var edit = new Command("edit", "Change what a task's file says. Only what you name changes.") { editName };
        var editFields = Fields(edit, adding: false);
        edit.SetAction((result, _) => RunAsync(service => service.ChangeTaskAsync(
            HttpMethod.Patch, ApiV1.Task(result.GetValue(editName)!), editFields(result), CancellationToken.None)));

        var oldName = TeamCommands.NameArgument("The task to rename.");
        var renamed = new Argument<string>("new-name") { Description = "What it is to be called." };
        var rename = new Command("rename", "Rename a task. Its state and runs stay with it.") { oldName, renamed };
        rename.SetAction((result, _) => RunAsync(service => service.ChangeTaskAsync(
            HttpMethod.Patch, ApiV1.Task(result.GetValue(oldName)!), new TaskChange(result.GetValue(renamed)), CancellationToken.None)));

        var removeName = TeamCommands.NameArgument("The task to remove.");
        var yes = new Option<bool>("--yes") { Description = "Remove without asking." };
        var remove = new Command("remove", "Take a task away. Its file is moved into removed/, not deleted.") { removeName, yes };
        remove.SetAction(async (result, _) =>
        {
            var name = result.GetValue(removeName)!;
            if (!result.GetValue(yes) && !await TeamCommands.ConfirmRemovalAsync("task", name, "file", openOutput()))
            {
                return 1;
            }

            return await RunAsync(service => service.ChangeTaskAsync(HttpMethod.Delete, ApiV1.Task(name), null, CancellationToken.None));
        });

        group.Subcommands.Add(add);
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

    // Adds the options for the fields of a file, and returns what reads them back as the change they ask for.
    private static Func<ParseResult, TaskChange> Fields(Command command, bool adding)
    {
        Option<string?> Text(string name, string description)
        {
            var option = new Option<string?>(name) { Description = description };
            command.Options.Add(option);
            return option;
        }

        var title = Text("--title", "What it is, on one line.");
        title.Required = adding;
        var prompt = Text("--prompt", "What the agent is asked to do, in place of what it is asked now.");
        prompt.Required = adding;
        var agent = Text("--agent", "The agent that does it. Without one, the lead agent chooses.");
        var cron = Text("--cron", "Five fields, such as \"0 8 * * 1-5\": run over and over.");
        var at = Text("--at", "yyyy-MM-ddTHH:mm in its time zone: run once at that time.");
        var timeZone = Text("--timezone", "The time zone of --cron or --at, such as Europe/London. Without one, this computer's.");
        var catchUp = Text("--catch-up", "once runs a recurring task one time for the times missed while off; skip does not.");
        Option<string[]>? unset = null;
        if (!adding)
        {
            unset = new Option<string[]>("--unset")
            {
                Description = "Take a setting out: agent, cron, at, timezone or catch-up. May be repeated.",
            };
            command.Options.Add(unset);
        }

        return result =>
        {
            var removed = unset is null ? null : result.GetValue(unset);
            return new TaskChange(
                Title: result.GetValue(title),
                Prompt: result.GetValue(prompt),
                Agent: result.GetValue(agent),
                Cron: result.GetValue(cron),
                At: result.GetValue(at),
                TimeZone: result.GetValue(timeZone),
                CatchUp: result.GetValue(catchUp),
                // Named as the options are, and sent as the file names them.
                Unset: removed is { Length: > 0 } ? [.. removed.Select(field => field.Replace('-', '_'))] : null);
        };
    }
}
