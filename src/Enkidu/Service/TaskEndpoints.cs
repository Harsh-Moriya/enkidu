using System.Globalization;
using System.Net.ServerSentEvents;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Agents;
using Enkidu.Core.Files;
using Enkidu.Core.Spaces;
using Enkidu.Core.Storage;
using Enkidu.Core.Tasks;
using Enkidu.Core.Team;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Enkidu.Service;

internal static class TaskEndpoints
{
    public static void MapTasks(
        this WebApplication app,
        EnkiduPaths paths,
        TaskStore store,
        TaskEditor editor,
        TaskRuns runs,
        WaitingApprovals waiting,
        FileCatalog files,
        NoticeFeed notices,
        TimeProvider time)
    {
        app.MapGet(ApiV1.Runs, IResult (string? endedAfter) =>
            !DateTimeOffset.TryParse(endedAfter, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var after)
                ? ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, "endedAfter must be a date and time, such as 2026-12-17T08:30:00Z.")
                : TypedResults.Json(new TaskRunReportList(runs.ReportsEndedAfter(after)), ContractsJsonContext.Default.TaskRunReportList));
        app.MapGet(ApiV1.Notices, (HttpResponse response, CancellationToken cancellationToken) =>
            TypedResults.ServerSentEvents(Frames(response, notices.FollowAsync(cancellationToken))));
        app.MapGet(ApiV1.Approvals, IResult (HttpRequest request) => !request.Query.ContainsKey("pending")
            ? ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, "Only the questions that are waiting can be listed: add ?pending.")
            : TypedResults.Json(new PendingApprovalList(waiting.List()), ContractsJsonContext.Default.PendingApprovalList));
        app.MapPost(ApiV1.ReleaseAllTasks, IResult (Guid? spaceId) =>
        {
            var space = SpaceLibrary.Find(paths, spaceId);
            if (spaceId is not null && space is null)
            {
                return ApiProblems.UnknownSpace();
            }

            return Act(() => runs.ReleaseAll(space is null ? TaskLibrary.ScanAll(paths).Tasks : TaskLibrary.Scan(paths, space.Name).Tasks));
        });
        app.MapPost($"{ApiV1.Tasks}/{{name}}/release", (string name) => Act(() => runs.Release(runs.Find(name))));
        app.MapPost($"{ApiV1.Tasks}/{{name}}/hold", (string name) => Act(() => (runs.Hold(runs.Find(name)), [])));
        app.MapPost($"{ApiV1.Tasks}/{{name}}/run", (string name) => Act(() => runs.Run(runs.Find(name))));
        app.MapGet($"{ApiV1.Tasks}/{{name}}/runs", IResult (string name, int? limit, string? before) =>
        {
            if (Paging.Refuse(limit, before, out var place) is { } refusal)
            {
                return refusal;
            }

            try
            {
                var most = limit ?? UsualRuns;
                // One more than asked for says whether there are more.
                var found = store.Runs(runs.Find(name).Id, most + 1, place);
                return TypedResults.Ok(new TaskRunList(
                    [.. found.Take(most).Select(run => run with { Files = files.PathsOfRun(run.Id) })],
                    found.Count > most ? new ListPlace(found[most - 1].CreatedAt, found[most - 1].Id).ToString() : null));
            }
            catch (TeamException refused)
            {
                return Refused(refused);
            }
        });
        // The claude program is not confined, so the web app takes the passkey to make or change a task it does.
        bool Asks(HttpContext context, string name, TaskChange change) => WebGate.LacksPasskey(context) && editor.ForClaudeCode(name, change);
        app.MapPost(ApiV1.Tasks, (TaskChange request, HttpContext context) =>
            string.IsNullOrWhiteSpace(request.Name)
                ? ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, "name is required.")
                : Asks(context, request.Name, request)
                    ? WebGate.AsksPasskey()
                    : TeamEndpoints.Result(() => editor.Make(tasks => tasks.Create(request.Name, request)), StatusCodes.Status201Created));
        app.MapPatch($"{ApiV1.Tasks}/{{name}}", (string name, TaskChange request, HttpContext context) =>
            Asks(context, name, request) ? WebGate.AsksPasskey() : TeamEndpoints.Result(() => editor.Make(tasks => tasks.Edit(name, request))));
        app.MapDelete($"{ApiV1.Tasks}/{{name}}", (string name) =>
            TeamEndpoints.Result(() => editor.Make(tasks => tasks.Remove(name))));
        app.MapGet(ApiV1.Tasks, IResult (Guid? spaceId) =>
        {
            var space = SpaceLibrary.Find(paths, spaceId);
            if (spaceId is not null && space is null)
            {
                return ApiProblems.UnknownSpace();
            }

            // Inside a space its tasks go by their own names; outside, every task is listed and told apart by its space.
            var scan = space is null ? TaskLibrary.ScanAll(paths) : TaskLibrary.Scan(paths, space.Name);
            string Name(TaskDefinition task) => space is null ? task.QualifiedName : task.Name;
            // The runs first: a run and the state it leaves its task in are saved together, so a state read later cannot lag behind.
            var lastRuns = store.LastRuns();
            var statuses = store.Statuses();
            var now = time.GetUtcNow();
            var released = store.Released();
            // The schedule never runs a time that had passed at the release, so only a run asked for can.
            bool Missed(TaskDefinition task) =>
                released.TryGetValue(task.Id, out var state)
                && TaskTiming.Missed(task, state.ReleasedAt, lastRuns.GetValueOrDefault(task.Id), time.LocalTimeZone);
            var asking = waiting.List().Where(question => question.Task is not null).GroupBy(question => question.Task!).ToDictionary(group => group.Key, group => group.Count());
            var items = scan.Tasks
                .Select(task =>
                {
                    var status = statuses.GetValueOrDefault(task.Id, TaskStatuses.Held);
                    return new TaskInfo(
                        task.Id,
                        Name(task),
                        task.Title,
                        task.Prompt,
                        task.IsRecurring ? TaskKinds.Recurring : TaskKinds.Once,
                        status,
                        task.Agent,
                        task.Space,
                        task.Cron,
                        task.At?.ToString("s", CultureInfo.InvariantCulture),
                        task.TimeZone,
                        task.IsRecurring ? task.CatchUp.ToString().ToLowerInvariant() : null,
                        status == TaskStatuses.Done ? null : TaskTiming.NextDue(task, now, time.LocalTimeZone),
                        lastRuns.GetValueOrDefault(task.Id),
                        task.HoldHours,
                        asking.GetValueOrDefault(task.QualifiedName),
                        task.CapUsd,
                        task.Runner,
                        task.Folder,
                        Missed(task));
                })
                .OrderBy(item => item.Name, StringComparer.Ordinal)
                .ToList();
            return TypedResults.Ok(new TaskList(items, [.. scan.Problems, .. UnknownAgents(paths, scan.Tasks, Name)]));
        });
    }

    private const int UsualRuns = 50;

    private static IResult Act(Func<(string Message, IReadOnlyList<Guid> Runs)> action)
    {
        try
        {
            var (message, runs) = action();
            return TypedResults.Json(new TaskActionResult(message, runs), ContractsJsonContext.Default.TaskActionResult);
        }
        catch (TeamException refused)
        {
            return Refused(refused);
        }
    }

    private static async IAsyncEnumerable<SseItem<Notice>> Frames(HttpResponse response, IAsyncEnumerable<Notice> followed)
    {
        // Headers go out at once, so that a client knows it is connected before anything has happened.
        await response.Body.FlushAsync(response.HttpContext.RequestAborted);
        await foreach (var notice in followed)
        {
            yield return new SseItem<Notice>(notice, notice.Type);
        }
    }

    private static IResult Refused(TeamException refused) => ApiProblems.Result(
        refused.Code == ErrorCodes.NotFound ? StatusCodes.Status404NotFound : StatusCodes.Status400BadRequest, refused.Code, refused.Message);

    // A task is kept when it names an agent that does not exist, so that the agent can be made after it.
    private static IEnumerable<TaskProblem> UnknownAgents(EnkiduPaths paths, IReadOnlyList<TaskDefinition> tasks, Func<TaskDefinition, string> name)
    {
        var agentsBySpace = new Dictionary<string, HashSet<string>>();
        foreach (var task in tasks.Where(task => task.Agent is not null))
        {
            var key = task.Space ?? "";
            if (!agentsBySpace.TryGetValue(key, out var agents))
            {
                agents = [.. AgentLibrary.Scan(paths, task.Space).Agents.Select(agent => agent.Name)];
                agentsBySpace[key] = agents;
            }

            if (!agents.Contains(task.Agent!))
            {
                yield return new TaskProblem(name(task), $"There is no agent named {task.Agent}, so the lead agent will have to choose one.");
            }
        }
    }
}
