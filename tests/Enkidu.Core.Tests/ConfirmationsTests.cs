namespace Enkidu.Core.Tests;

public class ConfirmationsTests
{
    [Fact]
    public void A_check_holds_for_its_session_for_five_minutes()
    {
        var time = new SettableTime { Now = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero) };
        var confirmed = new Confirmations(time);

        var before = confirmed.Holds("session");
        confirmed.Add("session");
        var other = confirmed.Holds("another");
        time.Now += TimeSpan.FromSeconds(299);
        var within = confirmed.Holds("session");
        time.Now += TimeSpan.FromSeconds(1);
        var after = confirmed.Holds("session");

        Assert.Equal((false, false, true, false), (before, other, within, after));
    }
}
