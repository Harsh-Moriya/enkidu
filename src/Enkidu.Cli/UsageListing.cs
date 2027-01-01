using System.Globalization;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>How what the model calls cost is shown in a terminal, and how a start for the range is read.</summary>
internal static class UsageListing
{
    /// <summary>The first day of a range from what follows <c>--since</c>: <c>7d</c> for the last seven days, today included, or a day written <c>yyyy-MM-dd</c>.</summary>
    /// <returns>The day, or null when the text is neither.</returns>
    public static DateOnly? Since(string text, DateOnly today)
    {
        text = text.Trim();
        if (text.EndsWith('d') && int.TryParse(text[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var days) && days >= 1 && days <= today.DayNumber + 1)
        {
            return today.AddDays(1 - days);
        }

        return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
    }

    /// <summary>A heading, a row for each group and a row for the total, with the columns lined up.</summary>
    public static IEnumerable<string> Lines(UsageReport report)
    {
        yield return $"By {report.By}, {report.From} to {report.To}";
        if (report.Total.Calls == 0)
        {
            yield return "No model calls in that time.";
            yield break;
        }

        var rows = new List<string[]> { new[] { "", "calls", "input", "output", "cached", "cost" } };
        rows.AddRange(report.Groups.Select(group => Row(Name(report.By, group), group)));
        rows.Add(Row("total", report.Total));
        var widths = Enumerable.Range(0, 6).Select(column => rows.Max(row => row[column].Length)).ToArray();
        foreach (var row in rows)
        {
            yield return string.Join("  ", row.Select((cell, column) => column == 0 ? cell.PadRight(widths[0]) : cell.PadLeft(widths[column]))).TrimEnd();
        }
    }

    /// <summary>A price in dollars, with how many calls it leaves out for having none; unknown when no call has one.</summary>
    public static string Cost(double? dollars, long unpricedCalls)
    {
        var calls = unpricedCalls == 1 ? "1 call" : $"{unpricedCalls} calls";
        if (dollars is not { } price)
        {
            return $"unknown ({calls})";
        }

        var shown = price switch
        {
            0 => "$0",
            < 0.0001 => "<$0.0001",
            _ => price.ToString("'$'0.0000", CultureInfo.InvariantCulture),
        };
        return unpricedCalls == 0 ? shown : $"{shown} (+{calls} not priced)";
    }

    // A chat is told apart by the end of its id, as in the list of chats, and its title is gone when it was deleted.
    private static string Name(string by, UsageGroup group) => by switch
    {
        // What was said before there was a chat belongs to none, and to no agent.
        UsageDimensions.Chat or UsageDimensions.Agent when group.Key.Length == 0 => "(outside a chat)",
        UsageDimensions.Chat => $"{group.Label ?? "(untitled or deleted chat)"} ({Tail(group.Key)})",
        UsageDimensions.Agent => group.Label ?? $"(removed agent {Tail(group.Key)})",
        _ => group.Key,
    };

    private static string Tail(string id) => id.Length <= 8 ? id : id[^8..];

    private static string[] Row(string name, UsageGroup group) =>
    [
        name,
        Count(group.Calls),
        Count(group.InputTokens),
        Count(group.OutputTokens),
        Count(group.CachedTokens),
        Cost(group.CostUsd, group.UnpricedCalls),
    ];

    private static string Count(long number) => number.ToString("N0", CultureInfo.InvariantCulture);
}
