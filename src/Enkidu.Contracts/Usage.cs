namespace Enkidu.Contracts;

/// <summary>What a model call was for.</summary>
public static class UsagePurposes
{
    public const string Reply = "reply";
    public const string Title = "title";
    public const string Summary = "summary";
    public const string Search = "search";
    public const string Image = "image";
    public const string Speech = "speech";

    public static IReadOnlyList<string> All { get; } = [Reply, Title, Summary, Search, Image, Speech];
}

/// <summary>What spending can be grouped by.</summary>
public static class UsageDimensions
{
    public const string Day = "day";
    public const string Agent = "agent";
    public const string Model = "model";
    public const string Chat = "chat";
    public const string Purpose = "purpose";

    public static IReadOnlyList<string> All { get; } = [Day, Agent, Model, Chat, Purpose];
}

/// <summary>The model calls of one day, agent, model, chat or purpose, added together.</summary>
/// <param name="Key">The day as <c>yyyy-MM-dd</c>, an agent's permanent id, a model, a conversation's id or a purpose; <c>total</c> for the total.</param>
/// <param name="Label">An agent's name or a chat's title, when it is still known; null otherwise.</param>
/// <param name="Calls">How many model calls.</param>
/// <param name="CachedTokens">How many input tokens were served from the provider's cache, counting calls that report none as none.</param>
/// <param name="CostUsd">The price of the calls that report one; null when none of them does.</param>
/// <param name="UnpricedCalls">How many of the calls report no price, so that <paramref name="CostUsd"/> is not taken for all of them.</param>
public sealed record UsageGroup(
    string Key, string? Label, long Calls, long InputTokens, long OutputTokens, long CachedTokens, double? CostUsd, long UnpricedCalls);

/// <param name="By">One of <see cref="UsageDimensions"/>.</param>
/// <param name="From">The first day counted, as <c>yyyy-MM-dd</c>, in the time zone the service keeps.</param>
/// <param name="To">The last day counted.</param>
/// <param name="Groups">The days in order, and the rest with the most tokens first.</param>
public sealed record UsageReport(string By, string From, string To, IReadOnlyList<UsageGroup> Groups, UsageGroup Total);
