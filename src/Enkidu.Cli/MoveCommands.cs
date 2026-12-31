using System.CommandLine;

namespace Enkidu.Cli;

/// <summary>The command <c>enkidu move</c>, which takes Enkidu to another computer and leaves this one off.</summary>
internal static class MoveCommands
{
    /// <param name="stop">Stops the service of this computer, where one is running.</param>
    /// <param name="startupOff">Turns off starting at boot where it starts this install, and says what it did; null when it did nothing.</param>
    public static Command Create(
        Installation installation, Func<DateTime> now, Func<TextWriter> openOutput, Func<Task> stop, Func<string?> startupOff)
    {
        var output = new Option<string?>("--output")
        {
            Description = "Where to save it: a file name, or a folder to put enkidu-move-<date>-<time>.zip in. Else the folder you are in.",
        };
        var cancel = new Option<bool>("--cancel") { Description = "Let this Enkidu, which was moved, start again." };
        var move = new Command(
            "move",
            "Save everything, keys included, in one file to restore on another computer, then stop the service here and keep it from starting.")
        {
            output,
            cancel,
        };
        move.SetAction(async (result, _) =>
        {
            CliApp.RefuseRemote(installation, "move");
            var moving = installation.Moving ?? throw new ServiceException("This enkidu cannot move.");
            var said = openOutput();
            if (result.GetValue(cancel))
            {
                moving.Cancel();
                await said.WriteLineAsync(
                    "This Enkidu can start again. Starting at boot is still off: `enkidu startup on` turns it on. "
                    + "If the other computer runs it now, stop that one first.");
                return 0;
            }

            var target = BackupCommands.Target(result.GetValue(output), "enkidu-move", now());
            if (File.Exists(target))
            {
                throw new ServiceException($"{target} already exists. Choose another name, or remove it first.");
            }

            // The home folder goes into the file, so a file written there would be read into itself without end.
            if (installation.Home is { } home && Path.GetFullPath(target).StartsWith(
                    Path.TrimEndingDirectorySeparator(home) + Path.DirectorySeparatorChar,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                throw new ServiceException($"{target} is inside the home folder, which goes into the file. Name a place outside it with --output.");
            }

            var partial = target + ".part";
            // Tried before anything is touched: a move that cannot write its file must not cost the service.
            try
            {
                File.Create(partial).Dispose();
                File.Delete(partial);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new ServiceException($"{target} cannot be written: {exception.Message}");
            }

            var movedBefore = moving.Refusal() is not null;
            string code;
            // Left before the service stops, so that nothing starts it again while the file is written.
            moving.Leave();
            try
            {
                await stop();
                code = moving.Write(partial);
                File.Move(partial, target);
            }
            catch
            {
                File.Delete(partial);
                if (!movedBefore)
                {
                    moving.Cancel();
                }

                throw;
            }

            await said.WriteLineAsync($"Saved {target} ({FileListing.Size(new FileInfo(target).Length)}).");
            await said.WriteLineAsync("Your keys are in it, sealed with this code, which is shown only now:");
            await said.WriteLineAsync();
            await said.WriteLineAsync($"    {code}");
            await said.WriteLineAsync();
            if (startupOff() is { } startup)
            {
                await said.WriteLineAsync(startup);
            }

            await said.WriteLineAsync(
                "This Enkidu is off and will not start here again, so that tasks and Telegram run in one place. `enkidu move --cancel` undoes that.");
            await said.WriteLineAsync("The file holds your chats too, so keep it private. To move to a new server, copy it there and run:");
            await said.WriteLineAsync(
                "  curl -fsSL https://github.com/Harsh-Moriya/enkidu/releases/latest/download/setup.sh | sudo sh -s -- <name> "
                + Path.GetFileName(target));
            await said.WriteLineAsync("On another computer that has enkidu, `enkidu restore <file>` takes it.");
            return 0;
        });
        return move;
    }
}
