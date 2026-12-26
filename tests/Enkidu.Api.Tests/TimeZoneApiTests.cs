using System.CommandLine;
using Enkidu.Cli;
using Enkidu.Contracts;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class TimeZoneApiTests : IAsyncLifetime
{
    // A zone no test computer is likely to be in, and one without daylight saving.
    private const string Zone = "Asia/Kathmandu";

    private readonly ApiTestHost _host = new();
    private readonly ListedModel _model = new(ListedModel.Says("done"));

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    private string Config => File.ReadAllText(_host.Paths.ConfigFile);

    private ServiceClient Client() => new(new ServiceEndpoint(_host.Service.Address, _host.Token));

    public async ValueTask InitializeAsync() => await _host.StartAsync(_model);

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task A_time_zone_set_applies_at_once_and_is_kept_across_a_restart()
    {
        var tasks = Directory.CreateDirectory(Path.Combine(_host.Paths.Home, "tasks")).FullName;
        File.WriteAllText(Path.Combine(tasks, "daily.md"), "---\nname: daily\ntitle: Daily\ncron: \"0 9 * * *\"\n---\n\nDo.\n");
        using var service = Client();

        var set = await service.SetTimeZoneAsync(Zone, Cancellation);
        var chat = await _host.CreateConversationAsync();
        using var stream = await _host.FollowAsync(chat);
        await _host.PostAsync(chat, "hello");
        await stream.UntilAsync(EventTypes.TurnCompleted);
        var released = await service.ActOnTasksAsync(ApiV1.ReleaseTask("daily"), Cancellation);

        Assert.Equal((Zone, true), (set.Id, set.Set));
        Assert.Equal(TimeSpan.FromMinutes(345), set.Now.Offset);
        Assert.Contains($"{Zone} (UTC+05:45)]", _model.Requests.First().Messages[^1].Content);
        Assert.Contains("09:00 +05:45", released.Message);
        Assert.Contains($"timezone: {Zone}", Config);

        await _host.StartAsync(_model);
        using var after = Client();
        var status = await after.FindStatusAsync(Cancellation);

        Assert.Equal((Zone, true), (status!.TimeZone!.Id, status.TimeZone.Set));
        Assert.Equal(Zone, after.Zone.Id);

        var unset = await after.SetTimeZoneAsync(null, Cancellation);

        Assert.Equal((TimeZoneInfo.Local.Id, false), (unset.Id, unset.Set));
        Assert.Equal(TimeZoneInfo.Local.Id, after.Zone.Id);
        Assert.DoesNotContain("timezone", Config);
    }

    [Theory]
    [InlineData("Mars/Olympus")]
    [InlineData("  ")]
    public async Task A_time_zone_that_does_not_exist_is_refused_and_nothing_changes(string zone)
    {
        using var service = Client();
        var before = Config;

        var failure = await Assert.ThrowsAsync<ServiceException>(() => service.SetTimeZoneAsync(zone, Cancellation));

        Assert.Contains("Europe/London", failure.Message);
        Assert.Equal(before, Config);
        Assert.False((await service.FindStatusAsync(Cancellation))!.TimeZone!.Set);
    }

    [Fact]
    public async Task The_command_shows_sets_and_unsets_it()
    {
        var before = await RunAsync();
        var set = await RunAsync(Zone);
        var shown = await RunAsync();
        var unset = await RunAsync("--unset");

        Assert.StartsWith($"{TimeZoneInfo.Local.Id} (UTC", before);
        Assert.Contains($"Enkidu now keeps {Zone} time (UTC+05:45)", set);
        Assert.Contains($"{Zone} (UTC+05:45), as you set it", shown);
        Assert.Contains("the time zone of the computer Enkidu runs on", unset);
        await Assert.ThrowsAsync<ServiceException>(() => RunAsync(Zone, "--unset"));
    }

    private async Task<string> RunAsync(params string[] arguments)
    {
        var installation = new Installation(
            () => new ServiceEndpoint(_host.Service.Address, _host.Token), new Dictionary<string, string>(), "logs");
        var output = new StringWriter();
        await new RootCommand { TimeZoneCommands.Create(installation, () => output) }
            .Parse(["timezone", .. arguments])
            .InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, Cancellation);
        return output.ToString();
    }
}
