using Enkidu.Cli;
using Enkidu.Contracts;

namespace Enkidu.Api.Tests;

public sealed class UsageListingTests
{
    private static readonly DateOnly Today = new(2026, 3, 10);

    [Theory]
    [InlineData("1d", "2026-03-10")]
    [InlineData("7d", "2026-03-04")]
    [InlineData(" 30d ", "2026-02-09")]
    [InlineData("2026-01-31", "2026-01-31")]
    public void A_start_is_a_number_of_days_counting_today_or_a_day(string text, string expected) =>
        Assert.Equal(expected, UsageListing.Since(text, Today)!.Value.ToString("yyyy-MM-dd"));

    [Theory]
    [InlineData("")]
    [InlineData("0d")]
    [InlineData("-3d")]
    [InlineData("d")]
    [InlineData("lately")]
    [InlineData("2026-13-01")]
    [InlineData("99999999d")]
    public void Anything_else_is_no_start(string text) => Assert.Null(UsageListing.Since(text, Today));

    [Theory]
    [InlineData(0.0132, 0, "$0.0132")]
    [InlineData(12.5, 0, "$12.5000")]
    [InlineData(0.00004, 0, "<$0.0001")]
    [InlineData(0.0, 0, "$0")]
    [InlineData(null, 1, "unknown (1 call)")]
    [InlineData(null, 3, "unknown (3 calls)")]
    [InlineData(0.24, 1, "$0.2400 (+1 call not priced)")]
    [InlineData(0.24, 11, "$0.2400 (+11 calls not priced)")]
    [InlineData(0.0, 2, "$0 (+2 calls not priced)")]
    public void A_cost_is_shown_in_dollars_with_the_calls_that_have_no_price_beside_it(double? dollars, long unpriced, string shown) =>
        Assert.Equal(shown, UsageListing.Cost(dollars, unpriced));

    [Fact]
    public void Each_group_has_a_row_with_the_columns_lined_up_and_the_total_last()
    {
        var report = new UsageReport(
            UsageDimensions.Model, "2026-03-01", "2026-03-10",
            [Group("p:big", 2, 1_500, 120, 400, 0.0132), Group("p:small", 1, 50, 5, 0, null, unpriced: 1)],
            Group("total", 3, 1_550, 125, 400, null, unpriced: 1));

        var lines = UsageListing.Lines(report).ToArray();

        Assert.Equal(
            [
                "By model, 2026-03-01 to 2026-03-10",
                "         calls  input  output  cached              cost",
                "p:big        2  1,500     120     400           $0.0132",
                "p:small      1     50       5       0  unknown (1 call)",
                "total        3  1,550     125     400  unknown (1 call)",
            ],
            lines);
    }

    [Fact]
    public void A_chat_is_told_apart_by_the_end_of_its_id_and_an_agent_that_is_gone_is_said_to_be()
    {
        var chat = Guid.CreateVersion7().ToString();
        var gone = Guid.CreateVersion7().ToString();
        var chats = new UsageReport(
            UsageDimensions.Chat, "2026-03-01", "2026-03-10",
            [Group(chat, 1, 1, 1, 0, 0.1, label: "Planning"), Group(gone, 1, 1, 1, 0, 0.1)],
            Group("total", 2, 2, 2, 0, 0.2));
        var agents = new UsageReport(
            UsageDimensions.Agent, "2026-03-01", "2026-03-10", [Group(gone, 1, 1, 1, 0, 0.1)], Group("total", 1, 1, 1, 0, 0.1));

        var chatLines = UsageListing.Lines(chats).ToArray();
        var agentLines = UsageListing.Lines(agents).ToArray();

        Assert.StartsWith($"Planning ({chat[^8..]})", chatLines[2]);
        Assert.StartsWith($"(untitled or deleted chat) ({gone[^8..]})", chatLines[3]);
        Assert.StartsWith($"(removed agent {gone[^8..]})", agentLines[2]);
    }

    [Fact]
    public void A_range_with_no_calls_says_so_instead_of_showing_an_empty_table()
    {
        var report = new UsageReport(UsageDimensions.Day, "2026-03-01", "2026-03-10", [], Group("total", 0, 0, 0, 0, 0));

        Assert.Equal(["By day, 2026-03-01 to 2026-03-10", "No model calls in that time."], UsageListing.Lines(report));
    }

    private static UsageGroup Group(
        string key, long calls, long input, long output, long cached, double? cost, long unpriced = 0, string? label = null) =>
        new(key, label, calls, input, output, cached, cost, unpriced);
}
