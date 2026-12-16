using Enkidu.Cli;
using Enkidu.Contracts;

namespace Enkidu.Api.Tests;

public sealed class ServiceVersionTests
{
    [Fact]
    public async Task A_service_of_the_same_build_is_accepted_without_a_word()
    {
        var notices = new StringWriter();

        await BackgroundService.CheckVersionAsync(new ServiceStatus(ProductVersion.Current, ApiV1.Version, 1), notices, destination: null);

        Assert.Equal("", notices.ToString());
    }

    [Theory]
    [InlineData(null, "Run `enkidu stop`, then try again.")]
    [InlineData("box", "Install the same enkidu on box, then run `enkidu --remote box stop` and try again.")]
    public async Task A_service_that_speaks_another_version_of_the_api_is_refused_with_what_to_do_there(string? destination, string remedy)
    {
        var refused = await Assert.ThrowsAsync<ServiceException>(() => BackgroundService.CheckVersionAsync(
            new ServiceStatus(ProductVersion.Current, ApiV1.Version + 1, 1), new StringWriter(), destination));

        Assert.Equal(
            $"The running service speaks version {ApiV1.Version + 1} of the API and this enkidu version {ApiV1.Version}. {remedy}", refused.Message);
    }

    [Theory]
    [InlineData(null, "enkidu stop")]
    [InlineData("box", "enkidu --remote box stop")]
    public async Task A_service_of_another_build_is_accepted_with_the_way_to_switch(string? destination, string stop)
    {
        var notices = new StringWriter { NewLine = "\n" };

        await BackgroundService.CheckVersionAsync(new ServiceStatus("0.0.1+old", ApiV1.Version, 1), notices, destination);

        Assert.Equal($"The running service is enkidu 0.0.1+old and this is {ProductVersion.Current}. Run `{stop}` to switch.\n", notices.ToString());
    }
}
