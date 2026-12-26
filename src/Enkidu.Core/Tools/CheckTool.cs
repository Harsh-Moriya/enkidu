using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Enkidu.Contracts;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;
using Enkidu.Core.Spaces;
using Enkidu.Core.Tasks;

namespace Enkidu.Core.Tools;

/// <summary>
/// The tool <c>check_enkidu</c>: what Enkidu's own records say about how it is doing, so that why something did not happen
/// is read rather than guessed. It changes nothing.
/// </summary>
public static partial class CheckTool
{
    public const string Name = "check_enkidu";

    private const int HoursLookedBack = 48;

    private const int MostOfEach = 10;

    private const int MostLogLines = 20;

    private static readonly ToolDefinition Definition = new(
        Name,
        "Looks at how you, Enkidu, are doing: whether the phone is reached, every task with its state, how its last run "
        + "went and whether its report reached the phone, questions waiting or never answered, replies that failed, and the warnings in your log. It only reads. Call "
        + "it when something of yours did not work or the user asks why.",
        JsonElement.Parse("""{ "type": "object", "properties": {} }"""));

    /// <param name="phone">How Telegram stands now.</param>
    /// <param name="waiting">The questions waiting for an answer now.</param>
    public static Tool Create(
        EnkiduPaths paths, TaskStore tasks, ConversationStore conversations, TimeProvider time, Secrets secrets, Sandbox sandbox,
        Func<TelegramStatus> phone, Func<IReadOnlyList<PendingApproval>> waiting) => new(
        Definition,
        (_, _) => new ToolIntent("Check how Enkidu is doing"),
        (_, context, _) =>
        {
            var reached = phone();
            return Task.FromResult<ToolOutput>(Report(
                paths, tasks, conversations, time, Service(secrets, sandbox, reached), reached.Paired, waiting(), context.Space));
        });

    // Names only: a key, a token and a pairing code are never given.
    private static IEnumerable<string> Service(Secrets secrets, Sandbox sandbox, TelegramStatus phone)
    {
        yield return $"- Version {ProductVersion.Current}";
        var keys = ProviderTable.All
            .Where(provider => provider.KeyName is { } name && secrets.Find(name) is not null)
            .Select(provider => provider.Name)
            .ToList();
        yield return $"- Provider keys set: {(keys.Count == 0 ? "none" : string.Join(", ", keys))}.";
        var telegram = !phone.Configured ? "not set up"
            : !phone.Paired ? "set up, but no phone is paired, so nothing reaches one"
            : $"a phone is paired{(phone.Bot is null ? "" : $" with @{phone.Bot}")}";
        yield return $"- Telegram: {telegram}.{(phone.Problem is null ? "" : $" Wrong now: {phone.Problem}")}";
        yield return sandbox.Settings.Mode == SandboxMode.Off ? "- The sandbox is turned off in config.yaml."
            : sandbox.Unavailable is { } reason ? $"- Programs you run are not confined: {reason}"
            : "- Programs you run are confined by bwrap.";
    }

    private static string Report(
        EnkiduPaths paths, TaskStore tasks, ConversationStore conversations, TimeProvider time,
        IEnumerable<string> service, bool paired, IReadOnlyList<PendingApproval> waiting, string? space)
    {
        var now = time.GetUtcNow();
        var since = now.AddHours(-HoursLookedBack);
        var zone = time.LocalTimeZone;
        // A chat in a space is told of that space alone. A space that cannot be found has nothing, rather than everything.
        Guid? spaceId = space is null ? null : SpaceLibrary.Scan(paths).Spaces.FirstOrDefault(found => found.Name == space)?.Id ?? Guid.Empty;
        var report = new StringBuilder($"It is {Shown(now, zone)}. Times are in {zone.Id} unless a zone is named.");

        Section(report, "The service", service);
        Tasks(report, paths, tasks, space, paired, now, zone);
        Section(report, "Waiting for an answer", waiting
            .Where(question => spaceId is not { } wanted || conversations.InSpace(question.ConversationId, wanted))
            .Select(question =>
                $"- {question.Tool}{(question.Task is null ? "" : $" in the task {question.Task}")}, asked {Shown(question.AskedAt, zone)}"
                + $"{(question.ExpiresAt is { } end ? $", declined if not answered by {Shown(end, zone)}" : "")}: {FirstLine(question.Summary)}"));
        Section(report, $"Questions nobody answered in the last {HoursLookedBack} hours", conversations
            .ExpiredApprovals(since, spaceId, MostOfEach)
            .Select(expired => $"- {Shown(expired.At, zone)} {expired.Tool}: {FirstLine(expired.Summary)}"));
        Section(report, $"Replies that failed in the last {HoursLookedBack} hours", conversations
            .FailedTurns(since, spaceId, MostOfEach)
            .Select(failed => $"- {Shown(failed.At, zone)} {(failed.Error is { } error ? $"{error.Code}: {error.Message}" : "no reason was recorded")}"));
        // The log is the whole service's, so a chat in a space is not given it.
        if (space is null)
        {
            Section(report, $"Warnings and errors in the log in the last {HoursLookedBack} hours", Logged(paths, since, zone).TakeLast(MostLogLines));
        }

        return report.ToString();
    }

    private static void Tasks(
        StringBuilder report, EnkiduPaths paths, TaskStore store, string? space, bool paired, DateTimeOffset now, TimeZoneInfo zone)
    {
        var scan = space is null ? TaskLibrary.ScanAll(paths) : TaskLibrary.Scan(paths, space);
        var lastRuns = store.LastRuns();
        var statuses = store.Statuses();
        var released = store.Released();
        Section(report, "Tasks", scan.Tasks
            .Select(task =>
            {
                var status = statuses.GetValueOrDefault(task.Id, TaskStatuses.Held);
                var last = lastRuns.GetValueOrDefault(task.Id);
                var line = new StringBuilder($"- {(space is null ? task.QualifiedName : task.Name)}: {status}, ");
                line.Append(task.IsRecurring
                    ? $"cron {task.Cron} {task.TimeZone ?? zone.Id}"
                    : task.At is { } at ? $"at {at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} {task.TimeZone ?? zone.Id}" : "no time");
                if (released.TryGetValue(task.Id, out var state))
                {
                    if (TaskTiming.Missed(task, state.ReleasedAt, last, zone))
                    {
                        line.Append(", missed: it will not run by itself");
                    }
                    else if (TaskTiming.NextDue(task, now, zone) is { } due)
                    {
                        line.Append($", next run {Shown(due, zone)}");
                    }
                }

                if (last is not null)
                {
                    line.Append($", last run {last.Status} {Shown(last.EndedAt ?? last.StartedAt ?? last.CreatedAt, zone)}");
                    if (last.Reason is { } reason)
                    {
                        line.Append($": {reason}");
                    }

                    if (last.EndedAt is not null)
                    {
                        var (reportedAt, problem) = store.ReportOf(last.Id);
                        line.Append(reportedAt is { } sent ? $" [its report reached the phone {Shown(sent, zone)}]"
                            : problem is not null ? $" [its report did not reach the phone: {problem}]"
                            : paired ? " [there is no record that its report reached the phone]"
                            : "");
                    }
                }

                return line.ToString();
            })
            .Order(StringComparer.Ordinal)
            .Concat(scan.Problems.Select(problem => $"- left out: {problem.Name}: {problem.Reason}")));
    }

    private static void Section(StringBuilder report, string title, IEnumerable<string> lines)
    {
        var text = string.Join('\n', lines);
        report.Append($"\n\n# {title}\n{(text.Length == 0 ? "None." : text)}");
    }

    // Each line of the log is one JSON object. Its stack is left out, and a line still being written is passed over.
    private static IEnumerable<string> Logged(EnkiduPaths paths, DateTimeOffset since, TimeZoneInfo zone)
    {
        if (!Directory.Exists(paths.LogDirectory))
        {
            yield break;
        }

        var files = new DirectoryInfo(paths.LogDirectory).EnumerateFiles("enkidu-*.log")
            .Where(file => file.LastWriteTimeUtc >= since.UtcDateTime)
            .OrderBy(file => file.Name, StringComparer.Ordinal);
        foreach (var file in files)
        {
            // The service is writing to it.
            using var reader = new StreamReader(new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            while (reader.ReadLine() is { } line)
            {
                if (Entry(line, since, zone) is { } entry)
                {
                    yield return entry;
                }
            }
        }
    }

    private static string? Entry(string line, DateTimeOffset since, TimeZoneInfo zone)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var entry = document.RootElement;
            if (!entry.TryGetProperty("@l", out var level) || level.GetString() is not ("Warning" or "Error" or "Fatal")
                || entry.GetProperty("@t").GetDateTimeOffset() is var at && at < since)
            {
                return null;
            }

            var said = Hole().Replace(
                entry.GetProperty("@mt").GetString()!,
                hole => entry.TryGetProperty(hole.Groups[1].Value, out var value) ? value.ToString() : hole.Value);
            var cause = entry.TryGetProperty("@x", out var exception) ? $" ({FirstLine(exception.GetString()!)})" : "";
            return $"- {Shown(at, zone)} {level.GetString()}: {said}{cause}";
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // A place in a message template for a value, such as {TaskId} or {Seconds:0.0}.
    [GeneratedRegex(@"\{[@$]?(\w+)(?:[,:][^}]*)?\}")]
    private static partial Regex Hole();

    private static string FirstLine(string text) => text.ReplaceLineEndings("\n").Split('\n')[0];

    private static string Shown(DateTimeOffset at, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(at, zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
