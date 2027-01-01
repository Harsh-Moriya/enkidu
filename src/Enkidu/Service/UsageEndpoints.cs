using System.Globalization;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Agents;
using Enkidu.Core.Conversations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Enkidu.Service;

internal static class UsageEndpoints
{
    /// <summary>How many days, the last one included, are counted when no start is given.</summary>
    private const int DefaultDays = 30;

    public static void MapUsage(this WebApplication app, UsageLog usage, EnkiduPaths paths, TimeProvider time) =>
        app.MapGet(ApiV1.Usage, IResult (string? by, string? from, string? to) =>
        {
            by ??= UsageDimensions.Day;
            if (!UsageDimensions.All.Contains(by))
            {
                return Invalid($"by must be one of {string.Join(", ", UsageDimensions.All)}.");
            }

            if (!TryDay(to, DateOnly.FromDateTime(time.GetLocalNow().DateTime), out var last))
            {
                return Invalid("to must be a day written yyyy-MM-dd.");
            }

            if (!TryDay(from, last.AddDays(1 - DefaultDays), out var first))
            {
                return Invalid("from must be a day written yyyy-MM-dd.");
            }

            if (first > last)
            {
                return Invalid("from must not be after to.");
            }

            var (groups, total) = usage.Summarize(by, first, last);
            return TypedResults.Ok(new UsageReport(
                by, UsageLog.Day(first), UsageLog.Day(last), by == UsageDimensions.Agent ? NamedAgents(groups, paths) : groups, total));
        });

    // The lead agent's chats record no agent, so they are put under its id. An agent whose folder is gone keeps its id, and
    // what was spent outside a chat has no key.
    private static List<UsageGroup> NamedAgents(IReadOnlyList<UsageGroup> groups, EnkiduPaths paths)
    {
        var agents = AgentLibrary.ScanAll(paths).Agents;
        var lead = agents.First(agent => agent.IsOrchestrator);
        return
        [
            .. groups.Select(group =>
            {
                if (group.Key == UsageLog.OutsideChat)
                {
                    return group with { Key = "" };
                }

                var agent = group.Key.Length == 0
                    ? lead
                    : agents.FirstOrDefault(known => known.Id.ToString() == group.Key);
                return agent is null ? group : group with { Key = agent.Id.ToString(), Label = agent.QualifiedName };
            }),
        ];
    }

    private static bool TryDay(string? text, DateOnly fallback, out DateOnly day)
    {
        if (text is null)
        {
            day = fallback;
            return true;
        }

        return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
    }

    private static IResult Invalid(string detail) =>
        ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, detail);
}
