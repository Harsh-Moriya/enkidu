using Enkidu.Core.Tasks;

namespace Enkidu.Core.Tests;

public sealed class TaskTimingTests
{
    private static readonly TimeZoneInfo Local = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    private static readonly DateTimeOffset Noon = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_recurring_task_is_next_due_at_its_next_occurrence_in_the_machines_time_zone()
    {
        // 08:00 in Tokyo is 23:00 UTC the evening before.
        var task = Recurring("0 8 * * *");

        var due = TaskTiming.NextDue(task, Noon, Local);

        Assert.Equal(new DateTimeOffset(2026, 12, 13, 23, 0, 0, TimeSpan.Zero), due);
    }

    [Fact]
    public void A_moment_that_is_itself_an_occurrence_is_not_due_again()
    {
        var task = Recurring("0 8 * * *");
        var exactly = new DateTimeOffset(2026, 12, 13, 8, 0, 0, TimeSpan.FromHours(9));

        Assert.Equal(exactly.AddDays(1), TaskTiming.NextDue(task, exactly, Local));
    }

    [Fact]
    public void A_task_that_names_a_time_zone_uses_it_and_not_the_machines()
    {
        var task = Recurring("0 8 * * *") with { TimeZone = "Europe/London" };

        var due = TaskTiming.NextDue(task, Noon, Local);

        Assert.Equal(new DateTimeOffset(2026, 12, 14, 8, 0, 0, TimeSpan.Zero), due);
    }

    [Fact]
    public void An_occurrence_in_the_hour_clocks_skip_forward_is_due_just_after_it()
    {
        // New York's clocks went from 02:00 to 03:00 on 8 March 2026, so 02:30 did not happen.
        var task = Recurring("30 2 * * *") with { TimeZone = "America/New_York" };
        var before = new DateTimeOffset(2026, 3, 8, 0, 0, 0, TimeSpan.Zero);

        var due = TaskTiming.NextDue(task, before, Local);

        Assert.Equal(new DateTimeOffset(2026, 3, 8, 7, 0, 0, TimeSpan.Zero), due);
    }

    [Fact]
    public void A_one_off_timed_task_is_due_at_its_time_in_its_zone_until_that_time_has_passed()
    {
        var task = Untimed() with { At = new DateTime(2026, 12, 14, 9, 0, 0), TimeZone = "Europe/London" };

        Assert.Equal(new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.Zero), TaskTiming.NextDue(task, Noon, Local));
        Assert.Null(TaskTiming.NextDue(task, new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.Zero), Local));
    }

    [Fact]
    public void A_one_off_time_that_does_not_exist_because_of_the_clocks_is_due_just_after_the_gap()
    {
        var task = Untimed() with { At = new DateTime(2026, 3, 8, 2, 30, 0), TimeZone = "America/New_York" };

        var due = TaskTiming.NextDue(task, new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero), Local);

        Assert.Equal(new DateTimeOffset(2026, 3, 8, 7, 30, 0, TimeSpan.Zero), due);
    }

    [Fact]
    public void A_task_with_no_time_is_never_due()
    {
        Assert.Null(TaskTiming.NextDue(Untimed(), Noon, Local));
    }

    private static TaskDefinition Untimed() =>
        new(Guid.NewGuid(), "task", "Task", "Do it.", null, null, null, null, CatchUp.Once);

    private static TaskDefinition Recurring(string cron) => Untimed() with { Cron = cron };
}
