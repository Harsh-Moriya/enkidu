namespace Enkidu.Core.Tests;

public sealed class TimeZoneSettingTests : IDisposable
{
    private const string Kept = "# Enkidu configuration.\nsandbox:\n  mode: off\n# timezone: Europe/London\n";

    private readonly TemporaryHome _home = new();

    public TimeZoneSettingTests() => Directory.CreateDirectory(_home.Paths.Home);

    public void Dispose() => _home.Dispose();

    private string Text => File.ReadAllText(_home.Paths.ConfigFile);

    private void Write(string text) => File.WriteAllText(_home.Paths.ConfigFile, text);

    [Fact]
    public void Saving_a_time_zone_changes_its_own_line_and_leaves_the_rest_of_the_file()
    {
        Write(Kept);

        EnkiduConfig.SaveTimeZone(_home.Paths, "Asia/Kathmandu");
        EnkiduConfig.SaveTimeZone(_home.Paths, "Europe/London");

        Assert.Equal(Kept + "timezone: Europe/London\n", Text);
        Assert.Equal("Europe/London", EnkiduConfig.Load(_home.Paths).TimeZone);

        EnkiduConfig.SaveTimeZone(_home.Paths, null);

        Assert.Equal(Kept, Text);
        Assert.Null(EnkiduConfig.Load(_home.Paths).TimeZone);
    }

    [Theory]
    [InlineData("sandbox:\n  mode: off", "sandbox:\n  mode: off\ntimezone: Europe/London\n")]
    [InlineData("timezone: UTC\r\nsandbox:\r\n  mode: off\r\n", "timezone: Europe/London\r\nsandbox:\r\n  mode: off\r\n")]
    public void The_files_own_line_endings_are_kept(string before, string after)
    {
        Write(before);

        EnkiduConfig.SaveTimeZone(_home.Paths, "Europe/London");

        Assert.Equal(after, Text);
    }

    [Theory]
    [InlineData("  sandbox:\n    mode: off\n")]
    // What follows the end of the document is not read, so the line would say nothing.
    [InlineData("sandbox:\n  mode: off\n...\n")]
    public void A_file_the_line_cannot_be_added_to_is_left_as_it_was(string written)
    {
        Write(written);

        Assert.Throws<InvalidDataException>(() => EnkiduConfig.SaveTimeZone(_home.Paths, "Europe/London"));

        Assert.Equal(written, Text);
    }

    [Fact]
    public void A_time_zone_that_does_not_exist_is_refused_when_the_file_is_read()
    {
        Write("timezone: Mars/Olympus\n");

        var failure = Assert.Throws<InvalidDataException>(() => EnkiduConfig.Load(_home.Paths));

        Assert.Contains("Mars/Olympus", failure.Message);
    }
}
