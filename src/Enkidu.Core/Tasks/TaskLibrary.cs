using System.Globalization;
using Cronos;
using Enkidu.Contracts;
using Enkidu.Core.Spaces;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Enkidu.Core.Tasks;

/// <summary>What a recurring task does about the runs it missed while the service was not running.</summary>
public enum CatchUp
{
    /// <summary>Run once, as soon as the service is up.</summary>
    Once,

    /// <summary>Wait for the next due time.</summary>
    Skip,
}

/// <param name="Id">The permanent id kept in the file; what the task's state and runs record.</param>
/// <param name="Name">The file's name without <c>.md</c>.</param>
/// <param name="Title">What the task is, on one line.</param>
/// <param name="Prompt">What the agent is asked to do: what follows the front matter.</param>
/// <param name="Agent">The agent that does it; null leaves it to the lead agent to hand it on.</param>
/// <param name="Cron">A five-field cron expression; set for a recurring task.</param>
/// <param name="At">The date and time of a one-off timed task, in the task's time zone.</param>
/// <param name="TimeZone">The time zone of <paramref name="Cron"/> or <paramref name="At"/>; null is the machine's own.</param>
/// <param name="CatchUp">What a recurring task does about missed runs.</param>
/// <param name="Space">The name of the space the task belongs to; null for one that works everywhere.</param>
/// <param name="HoldHours">How many hours a run of the task waits for an answer about a call it needs approval for; null is <see cref="TaskRuns.DefaultHoldHours"/>.</param>
/// <param name="CapUsd">The most a run of the task may spend, in dollars; null for no limit of its own.</param>
/// <param name="Runner">Who does it: <see cref="ClaudeCodeRunner"/> for a job run by the claude program; null for Enkidu's own agents.</param>
/// <param name="Folder">The folder a claude-code job runs in, as a full path.</param>
public sealed record TaskDefinition(
    Guid Id,
    string Name,
    string Title,
    string Prompt,
    string? Agent,
    string? Cron,
    DateTime? At,
    string? TimeZone,
    CatchUp CatchUp,
    string? Space = null,
    double? HoldHours = null,
    double? CapUsd = null,
    string? Runner = null,
    string? Folder = null)
{
    /// <summary>The runner that has the claude program do the work.</summary>
    public const string ClaudeCodeRunner = "claude-code";

    public bool IsRecurring => Cron is not null;

    public bool IsClaudeCode => Runner == ClaudeCodeRunner;

    /// <summary>The name that tells the task apart from outside its space: <c>space:name</c>.</summary>
    public string QualifiedName => Space is null ? Name : $"{Space}:{Name}";
}

/// <param name="Tasks">The usable tasks, by name.</param>
/// <param name="Problems">The files left out, by name.</param>
public sealed record TaskScan(IReadOnlyList<TaskDefinition> Tasks, IReadOnlyList<TaskProblem> Problems);

/// <summary>
/// The tasks in the home folder and its spaces: <c>tasks/&lt;name&gt;.md</c>, a front matter block and then the prompt.
/// Each file keeps a permanent <c>id</c>, which Enkidu adds to it when it is missing, so that a task's state and runs stay
/// with it when the file is renamed.
/// </summary>
public static class TaskLibrary
{
    private static readonly string[] AtFormats = ["yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss"];

    private const string Extension = ".md";

    private const int LongestTitle = 200;

    /// <summary>The most hours a run may be told to wait for an answer: thirty days.</summary>
    internal const int LongestHold = 720;

    internal const int LargestCap = 100_000;

    // Adding an id rewrites a file, which two scans at once must not both do.
    private static readonly Lock Scanning = new();

    /// <summary>Reads the tasks afresh, so that an edit applies at once: those that work everywhere, then each space's.</summary>
    public static TaskScan ScanAll(EnkiduPaths paths, bool writeIds = true)
    {
        lock (Scanning)
        {
            var found = new List<TaskDefinition>();
            var problems = new List<TaskProblem>();
            ReadFolder(paths, space: null, writeIds, found, problems);
            foreach (var space in SpaceLibrary.Scan(paths, writeIds).Spaces)
            {
                ReadFolder(paths, space.Name, writeIds, found, problems);
            }

            found = FrontMatter.WithUniqueIds(
                found, task => task.Id, task => task.QualifiedName, "task file", (file, reason) => problems.Add(new TaskProblem(file, reason)));
            return new TaskScan(found, problems);
        }
    }

    /// <summary>
    /// The tasks a chat in a space sees: those that work everywhere and the space's own, which take the place of one with
    /// the same name.
    /// </summary>
    /// <param name="space">The space's name; null outside every space.</param>
    public static TaskScan Scan(EnkiduPaths paths, string? space)
    {
        var all = ScanAll(paths);
        var own = all.Tasks.Where(task => space is not null && task.Space == space).ToList();
        var everywhere = all.Tasks.Where(task => task.Space is null && own.All(mine => mine.Name != task.Name));
        return new TaskScan(
            [.. everywhere.Concat(own).OrderBy(task => task.Name, StringComparer.Ordinal)],
            [.. all.Problems.Where(problem => !problem.Name.Contains(':') || (space is not null && problem.Name.StartsWith($"{space}:", StringComparison.Ordinal)))]);
    }

    /// <summary>The task a file with this text holds, or why the file would be left out.</summary>
    internal static (TaskDefinition? Task, string? Problem) Parse(string? space, string name, string text) => Load(space, name, text, out _);

    private static void ReadFolder(EnkiduPaths paths, string? space, bool writeIds, List<TaskDefinition> found, List<TaskProblem> problems)
    {
        var directory = paths.TasksDirectoryOf(space);
        if (!Directory.Exists(directory))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(directory, $"*{Extension}").Order(StringComparer.Ordinal))
        {
            Read(space, Path.GetFileNameWithoutExtension(file), file, writeIds, found, problems);
        }
    }

    private static void Read(string? space, string name, string file, bool writeIds, List<TaskDefinition> found, List<TaskProblem> problems)
    {
        var shown = space is null ? name : $"{space}:{name}";
        try
        {
            var text = SharedFile.ReadAllText(file);
            var (task, reason) = Load(space, name, text, out var addId);
            if (task is null)
            {
                problems.Add(new TaskProblem(shown, reason!));
                return;
            }

            if (addId && writeIds)
            {
                File.WriteAllText(file, FrontMatter.WithId(text, task.Id));
            }

            found.Add(task);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            problems.Add(new TaskProblem(shown, $"The file could not be read or given an id: {exception.Message}"));
        }
    }

    // The task, or what is wrong with the file. An id that is missing is made new.
    private static (TaskDefinition? Task, string? Problem) Load(string? space, string name, string text, out bool addId)
    {
        addId = false;
        if (FrontMatter.Split(text) is not { } parts)
        {
            return (null, $"A task file must start with a {FrontMatter.Fence} block holding name and title.");
        }

        TaskFront? front;
        try
        {
            front = new DeserializerBuilder().WithNamingConvention(UnderscoredNamingConvention.Instance).IgnoreUnmatchedProperties().Build()
                .Deserialize<TaskFront?>(parts.Front);
        }
        catch (YamlException exception)
        {
            return (null, $"The front matter is not valid YAML: {YamlFile.Problem<TaskFront>(exception, parts.Front, UnderscoredNamingConvention.Instance)}");
        }

        if (Check(name, front, parts.Body) is { } problem)
        {
            return (null, problem);
        }

        if (FrontMatter.Identify(front!.Id) is not { } identity)
        {
            return (null, $"The id \"{front.Id}\" is not a GUID. Remove it and Enkidu adds one.");
        }

        addId = identity.IsNew;
        return (new TaskDefinition(
            identity.Id,
            name,
            FrontMatter.OneLine(front.Title!),
            parts.Body,
            front.Agent?.Trim(),
            front.Cron,
            ParseAt(front.At),
            front.Timezone,
            front.CatchUp == "skip" ? CatchUp.Skip : CatchUp.Once,
            space,
            front.HoldHours,
            front.CapUsd,
            front.Runner,
            front.Folder?.Trim()), null);
    }

    private static string? Check(string name, TaskFront? front, string prompt)
    {
        if (string.IsNullOrWhiteSpace(front?.Name))
        {
            return "The front matter has no name.";
        }

        if (front.Name != name)
        {
            return $"The name \"{front.Name}\" must be the same as the file's, \"{name}\".";
        }

        if (!FrontMatter.IsName(name))
        {
            return $"A task's name has lowercase letters, digits and single hyphens only, and is at most {FrontMatter.LongestName} characters.";
        }

        if (string.IsNullOrWhiteSpace(front.Title))
        {
            return "The front matter has no title.";
        }

        if (FrontMatter.OneLine(front.Title).Length > LongestTitle)
        {
            return $"The title is longer than {LongestTitle} characters.";
        }

        if (prompt.Length == 0)
        {
            return "The task has no prompt: it is what follows the front matter.";
        }

        if (front.Agent is not null && string.IsNullOrWhiteSpace(front.Agent))
        {
            return "The agent is blank. Leave it out to let the lead agent choose.";
        }

        if (front.HoldHours is { } hours && !(hours > 0 && hours <= LongestHold))
        {
            return $"The hold_hours must be more than 0 and at most {LongestHold}: the hours a run waits for an answer.";
        }

        if (front.CapUsd is { } cap && !(cap > 0 && cap <= LargestCap))
        {
            return $"The cap_usd must be more than 0 and at most {LargestCap}: the most a run may spend, in dollars.";
        }

        return CheckRunner(front) ?? CheckTiming(front);
    }

    private static string? CheckRunner(TaskFront front)
    {
        if (front.Runner is not null and not TaskDefinition.ClaudeCodeRunner)
        {
            return $"The runner must be {TaskDefinition.ClaudeCodeRunner}, or left out to use Enkidu's own agents, not \"{front.Runner}\".";
        }

        if (front.Runner is null)
        {
            return front.Folder is null ? null : $"The folder applies only to a task whose runner is {TaskDefinition.ClaudeCodeRunner}.";
        }

        if (front.Agent is not null)
        {
            return $"A task run by {TaskDefinition.ClaudeCodeRunner} has no agent: the claude program does the work.";
        }

        return front.Folder is { } folder && Path.IsPathFullyQualified(folder.Trim())
            ? null
            : $"A task run by {TaskDefinition.ClaudeCodeRunner} needs a folder to work in, as a full path.";
    }

    private static string? CheckTiming(TaskFront front)
    {
        if (front.Cron is not null && front.At is not null)
        {
            return "A task has either cron, to recur, or at, to run once at a time, and not both.";
        }

        if (front.Cron is not null && !CronExpression.TryParse(front.Cron, CronFormat.Standard, out _))
        {
            return $"The cron \"{front.Cron}\" is not a five-field cron expression: minute, hour, day of month, month, day of week.";
        }

        if (front.At is not null && ParseAt(front.At) is null)
        {
            return $"The at \"{front.At}\" must be a date and time such as 2026-12-14T09:00, in the task's time zone.";
        }

        if (front.Timezone is not null && !TimeZoneInfo.TryFindSystemTimeZoneById(front.Timezone, out _))
        {
            return $"The timezone \"{front.Timezone}\" is not a time zone this machine knows. Names such as Europe/London work.";
        }

        if (front.CatchUp is not null && front.Cron is null)
        {
            return "catch_up applies only to a recurring task, which has a cron.";
        }

        return front.CatchUp is null or "once" or "skip" ? null : $"The catch_up must be once or skip, not \"{front.CatchUp}\".";
    }

    private static DateTime? ParseAt(string? text) =>
        DateTime.TryParseExact(text, AtFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : null;

    private sealed class TaskFront
    {
        public string? Id { get; set; }

        public string? Name { get; set; }

        public string? Title { get; set; }

        public string? Agent { get; set; }

        public string? Cron { get; set; }

        public string? At { get; set; }

        public string? Timezone { get; set; }

        public string? CatchUp { get; set; }

        public double? HoldHours { get; set; }

        public double? CapUsd { get; set; }

        public string? Runner { get; set; }

        public string? Folder { get; set; }
    }
}
