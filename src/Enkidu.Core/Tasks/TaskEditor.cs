using System.Globalization;
using Enkidu.Contracts;
using Enkidu.Core.Agents;
using Enkidu.Core.Spaces;
using Enkidu.Core.Team;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tasks;

/// <summary>
/// Creates, changes, renames and removes task files, so that they are written the same way whoever asks. Nothing is saved
/// that would not be read back.
/// </summary>
/// <param name="paths">Where the tasks are.</param>
/// <param name="store">Where a task's state is kept, which a task made released is given.</param>
/// <param name="time">Says whether a task's time has passed, and dates the files that are removed.</param>
/// <param name="runners">The names of the runners there are, as no task is saved for another.</param>
public sealed class TaskEditor(EnkiduPaths paths, TaskStore store, TimeProvider time, IReadOnlyCollection<string> runners)
{
    // Two changes at once could both find a name free, or each write over what the other made of a file.
    private static readonly Lock Changing = new();

    private static readonly string[] Removable = ["agent", "cron", "at", "timezone", "catch_up", "hold_hours", "cap_usd", "runner", "folder"];

    /// <summary>Told of a task that was made released, so that one with no time, or whose time has passed, is started at once.</summary>
    public Action<Guid>? Released { get; set; }

    /// <summary>Whether a change makes or changes a task that a runner does.</summary>
    /// <param name="name">The task's name; <c>space:name</c> for a task of a space.</param>
    public bool ForRunner(string name, TaskChange change)
    {
        if (change.Runner is not null || change.Folder is not null)
        {
            return true;
        }

        try
        {
            // Read from the file, as one that does not load yet may be made to load by this change.
            return FrontMatterEdit.Front(SharedFile.ReadAllText(Existing(name).File))?.GetValueOrDefault("runner") is not null;
        }
        catch (TeamException)
        {
            // There is no such task, which the change itself says.
            return false;
        }
    }

    /// <summary>Makes a plan and carries it out, with nothing else changing in between.</summary>
    /// <exception cref="TeamException">The change cannot be made.</exception>
    public string Make(Func<TaskEditor, TeamPlan> plan)
    {
        lock (Changing)
        {
            try
            {
                return plan(this).Apply();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new TeamException(ErrorCodes.InvalidRequest, $"The files could not be changed: {exception.Message}");
            }
        }
    }

    /// <param name="name">The task's name; <c>space:name</c> for a task of a space.</param>
    /// <param name="change">What its file says. A title and a prompt are required.</param>
    /// <param name="allowed">
    /// Whether the user was asked about this change and allowed it. A time that had not passed when they were asked may have
    /// passed since, and the task then starts at once instead of being refused.
    /// </param>
    public TeamPlan Create(string name, TaskChange change, bool allowed = false)
    {
        var target = Parse(name);
        if (File.Exists(target.File))
        {
            throw new TeamException(ErrorCodes.AlreadyExists, $"There is already a task at {Shown(target.File)}.");
        }

        if (string.IsNullOrWhiteSpace(change.Title))
        {
            throw Invalid("A title is required.");
        }

        if (string.IsNullOrWhiteSpace(change.Prompt))
        {
            throw Invalid("A prompt is required.");
        }

        Check(target, change);
        var text = FrontMatterEdit.Rewrite("---\n---\n", Fields(change), change.Unset, change.Prompt, target.Name);
        var task = Verify(target, text);
        var released = change.Released == true;
        if (released && !allowed)
        {
            RefusePassed(task);
        }

        var starts = released
            ? "It starts released: it runs at once if it has no time, and otherwise when its time comes."
            : "It starts held: nothing runs until you release it.";
        return new TeamPlan(
            $"Create {Shown(target.File)}:\n{Diff.Whole(text)}\n{starts}",
            () =>
            {
                var id = Guid.CreateVersion7();
                Directory.CreateDirectory(Path.GetDirectoryName(target.File)!);
                File.WriteAllText(target.File, FrontMatter.WithId(text, id));
                var late = released && HasPassed(task);
                if (released)
                {
                    store.SetStatus(id, TaskStatuses.Released);
                    Released?.Invoke(id);
                }

                return $"Created the task {target.Shown}, in {Shown(target.File)}. {(late ? "Its time had passed by then, so it was started at once." : starts)}";
            });
    }

    /// <summary>Changes what a file says, or renames the task when the change names another name.</summary>
    /// <param name="allowed">As for <see cref="Create"/>.</param>
    public TeamPlan Edit(string name, TaskChange change, bool allowed = false)
    {
        var target = Existing(name);
        if (change.Released is not null)
        {
            throw Invalid("Whether a task is released is said when it is made, and not by changing it.");
        }

        // In a space's own files its tasks go by their bare names, so space:name given there means the same task.
        if (change.Name is { } given
            && (target.Space is not null && given.StartsWith($"{target.Space}:", StringComparison.Ordinal) ? given[(target.Space.Length + 1)..] : given) is var asked
            && asked != target.Name)
        {
            return change with { Name = null } == new TaskChange()
                ? Rename(target, asked)
                : throw Invalid("Rename on its own, and make other changes separately.");
        }

        if (change with { Name = null } == new TaskChange())
        {
            throw Invalid("Say what to change.");
        }

        Check(target, change);
        var before = SharedFile.ReadAllText(target.File);
        var after = FrontMatterEdit.Rewrite(before, Fields(change), change.Unset, change.Prompt);
        if (after == before)
        {
            throw Invalid("That is how it is already.");
        }

        var task = Verify(target, after);
        // A released task moved to a time that is over would never start, or would start without a word that it was due.
        if (!allowed && (change.At ?? change.TimeZone) is not null && IsReleased(target))
        {
            RefusePassed(task);
        }

        return new TeamPlan(
            $"Change {Shown(target.File)}:\n{Diff.Whole(before.ReplaceLineEndings("\n"), after.ReplaceLineEndings("\n"))}",
            () =>
            {
                File.WriteAllText(target.File, after);
                return $"Changed the task {target.Shown}, in {Shown(target.File)}.";
            });
    }

    /// <summary>Moves the file out of the way, keeping it.</summary>
    public TeamPlan Remove(string name)
    {
        var target = Existing(name);
        var stops = IsReleased(target) ? "\nIt is released, so removing it stops it from running." : "";
        return new TeamPlan(
            $"Remove the task {target.Shown}: {Shown(target.File)} moves into removed/, where it is kept.{stops}",
            () =>
            {
                var removed = Path.Combine(paths.Home, "removed");
                Directory.CreateDirectory(removed);
                var stem = $"{time.GetLocalNow():yyyyMMdd-HHmmss}-task-{target.Shown.Replace(':', '-')}";
                var destination = Path.Combine(removed, $"{stem}.md");
                for (var copy = 2; File.Exists(destination); copy++)
                {
                    destination = Path.Combine(removed, $"{stem}-{copy}.md");
                }

                File.Move(target.File, destination);
                store.NoteRemoved(Shown(destination), Shown(target.File));
                return $"Removed the task {target.Shown}. Its file is now {Shown(destination)}.{stops}";
            });
    }

    private TeamPlan Rename(Target target, string newName)
    {
        var renamed = Parse(target.Space is null ? newName : $"{target.Space}:{newName}");
        if (File.Exists(renamed.File))
        {
            throw new TeamException(ErrorCodes.AlreadyExists, $"The name {newName} is taken.");
        }

        // The id stays in the file, so the task keeps its state and its runs.
        var own = FrontMatterEdit.Rewrite(SharedFile.ReadAllText(target.File), [], null, null, newName);
        Verify(renamed, own);
        return new TeamPlan(
            $"Rename the task {target.Shown} to {renamed.Shown}: {Shown(target.File)} becomes {Shown(renamed.File)}.",
            () =>
            {
                File.Move(target.File, renamed.File);
                File.WriteAllText(renamed.File, own);
                return $"Renamed the task {target.Shown} to {renamed.Shown}.";
            });
    }

    private sealed record Target(string? Space, string Name, string File)
    {
        public string Shown => Space is null ? Name : $"{Space}:{Name}";
    }

    // A name becomes part of a path, so it is held to the shape of a name before anything is looked up by it.
    private Target Parse(string name)
    {
        var colon = name.IndexOf(':');
        var space = colon < 0 ? null : name[..colon];
        var own = name[(colon + 1)..];
        if (!FrontMatter.IsName(own) || (space is not null && !FrontMatter.IsName(space)))
        {
            throw Invalid($"A name has lowercase letters, digits and single hyphens only, and is at most {FrontMatter.LongestName} characters.");
        }

        if (space is not null && SpaceLibrary.Scan(paths).Spaces.All(listed => listed.Name != space))
        {
            throw new TeamException(ErrorCodes.NotFound, $"There is no space named {space}.");
        }

        return new Target(space, own, Path.Combine(paths.TasksDirectoryOf(space), own + ".md"));
    }

    private Target Existing(string name)
    {
        var target = Parse(name);
        return File.Exists(target.File) ? target : throw new TeamException(ErrorCodes.NotFound, $"There is no task named {name}.");
    }

    // What the loader does not check, or only reports once the file is saved.
    private void Check(Target target, TaskChange change)
    {
        if (change.Unset?.FirstOrDefault(field => !Removable.Contains(field)) is { } kept)
        {
            throw Invalid($"{kept} cannot be unset. What can: {string.Join(", ", Removable)}.");
        }

        if (change.Unset?.FirstOrDefault(field => Fields(change).Any(given => given.Key == field)) is { } both)
        {
            throw Invalid($"{both} cannot be set and unset at once.");
        }

        if (change.Agent is { } agent && AgentLibrary.Scan(paths, target.Space).Agents.All(listed => listed.Name != agent))
        {
            throw Invalid($"There is no agent named {agent}.");
        }
    }

    private static IEnumerable<(string Key, object Value)> Fields(TaskChange change)
    {
        (string Key, object? Value)[] fields =
        [
            ("title", change.Title is { } title ? FrontMatter.OneLine(title) : null),
            ("agent", change.Agent),
            ("cron", change.Cron),
            ("at", change.At),
            ("timezone", change.TimeZone),
            ("catch_up", change.CatchUp),
            ("hold_hours", change.HoldHours),
            ("cap_usd", change.CapUsd),
            ("runner", change.Runner),
            ("folder", change.Folder),
        ];
        return fields.Where(field => field.Value is not null).Select(field => (field.Key, field.Value!));
    }



    private TaskDefinition Verify(Target target, string text)
    {
        if (FrontMatterEdit.Readable(text) is { } unreadable)
        {
            throw Invalid(unreadable);
        }

        var (task, problem) = TaskLibrary.Parse(target.Space, target.Name, text);
        if (task is null)
        {
            throw Invalid(problem!);
        }

        return task.Runner is null || runners.Contains(task.Runner)
            ? task
            : throw Invalid(
                $"There is no runner named \"{task.Runner}\". Installed extensions provide: "
                + $"{(runners.Count == 0 ? "none" : string.Join(", ", runners.Order(StringComparer.Ordinal)))}.");
    }

    private bool IsReleased(Target target) =>
        FrontMatterEdit.Front(SharedFile.ReadAllText(target.File))?.GetValueOrDefault("id") is string written
        && Guid.TryParse(written, out var id)
        && store.Statuses().GetValueOrDefault(id) == TaskStatuses.Released;

    private bool HasPassed(TaskDefinition task) => TaskTiming.AtTime(task, time.LocalTimeZone) <= time.GetUtcNow();

    // Said with the time it is where the task runs, which is what whoever chose the time needs to choose again.
    private void RefusePassed(TaskDefinition task)
    {
        if (!HasPassed(task))
        {
            return;
        }

        var zone = TaskTiming.ZoneOf(task, time.LocalTimeZone);
        var now = TimeZoneInfo.ConvertTime(time.GetUtcNow(), zone);
        throw Invalid(string.Create(
            CultureInfo.InvariantCulture,
            $"The time {task.At:yyyy-MM-dd HH:mm} in {zone.Id} has passed: it is {now:yyyy-MM-dd HH:mm} there now. Give a later time."));
    }

    private string Shown(string path) => Path.GetRelativePath(paths.Home, path).Replace('\\', '/');

    private static TeamException Invalid(string message) => new(ErrorCodes.InvalidRequest, message);
}
