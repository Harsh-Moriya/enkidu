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
/// <param name="time">Dates the files that are removed.</param>
public sealed class TaskEditor(EnkiduPaths paths, TaskStore store, TimeProvider time)
{
    // Two changes at once could both find a name free, or each write over what the other made of a file.
    private static readonly Lock Changing = new();

    private static readonly string[] Removable = ["agent", "cron", "at", "timezone", "catch_up", "hold_hours", "cap_usd", "runner", "folder"];

    /// <summary>Told of a task that was made released, so that one with no time is started at once.</summary>
    public Action<Guid>? Released { get; set; }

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
    public TeamPlan Create(string name, TaskChange change)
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
        Verify(target, text);
        var released = change.Released == true;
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
                if (released)
                {
                    store.SetStatus(id, TaskStatuses.Released);
                    Released?.Invoke(id);
                }

                return $"Created the task {target.Shown}, in {Shown(target.File)}. {starts}";
            });
    }

    /// <summary>Changes what a file says, or renames the task when the change names another name.</summary>
    public TeamPlan Edit(string name, TaskChange change)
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

        Verify(target, after);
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
        var released = FrontMatterEdit.Front(SharedFile.ReadAllText(target.File))?.GetValueOrDefault("id") is string written
            && Guid.TryParse(written, out var id)
            && store.Statuses().GetValueOrDefault(id) == TaskStatuses.Released;
        var stops = released ? "\nIt is released, so removing it stops it from running." : "";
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



    private static void Verify(Target target, string text)
    {
        var problem = FrontMatterEdit.Readable(text) ?? TaskLibrary.Problem(target.Space, target.Name, text);
        if (problem is not null)
        {
            throw Invalid(problem);
        }
    }

    private string Shown(string path) => Path.GetRelativePath(paths.Home, path).Replace('\\', '/');

    private static TeamException Invalid(string message) => new(ErrorCodes.InvalidRequest, message);
}
