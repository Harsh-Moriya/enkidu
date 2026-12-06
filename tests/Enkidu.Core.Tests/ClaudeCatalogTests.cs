using Enkidu.Core.Models;

namespace Enkidu.Core.Tests;

public sealed class ClaudeCatalogTests
{
    [Fact]
    public async Task The_built_in_aliases_are_listed_as_models_that_take_images()
    {
        var entries = await ClaudeCatalog.FetchAsync([], TestContext.Current.CancellationToken);

        Assert.Equal(["claude:haiku", "claude:opus", "claude:sonnet"], entries.Select(entry => entry.Info.Id).Order(StringComparer.Ordinal));
        Assert.All(entries, entry =>
        {
            Assert.True(entry.SupportsTools);
            Assert.True(entry.Info.AcceptsImages);
            Assert.Equal("claude", entry.Info.Provider);
            Assert.Null(entry.Info.ContextLength);
            Assert.Empty(entry.Info.Reasoning.Levels);
            Assert.False(entry.Info.Reasoning.Mandatory);
        });
    }

    [Fact]
    public async Task Models_added_in_the_config_are_listed_once_even_when_named_again()
    {
        var entries = await ClaudeCatalog.FetchAsync(["claude-fable-5-2", "opus", "claude-fable-5-2"], TestContext.Current.CancellationToken);

        Assert.Equal(4, entries.Count);
        Assert.Contains(entries, entry => entry.Info.Id == "claude:claude-fable-5-2" && entry.Info.Name == "claude-fable-5-2");
    }
}
