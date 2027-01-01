using Enkidu.Core.CustomTools;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class ToolUpdatesTests
{
    [Theory]
    [InlineData("old", false, "new")]
    [InlineData("old+confined", false, "new+confined")]
    [InlineData("older", false, null)]
    [InlineData("older+confined", false, null)]
    [InlineData(null, false, null)]
    [InlineData("old", true, null)]
    public void Updating_counts_as_approval_only_for_a_version_approved_as_it_stood_that_asks_for_no_more(
        string? trusted, bool wider, string? carried) =>
        Assert.Equal(carried, ToolUpdates.Carried(trusted, "old", wider ? ["the network"] : [], "new"));

    [Fact]
    public void Each_changed_stretch_is_shown_with_its_surroundings_and_what_lies_between_is_left_out()
    {
        var before = "a\nb\nc\nd\ne\nf\ng\nh\ni\nj\n";

        Assert.Equal(
            "@@ line 1 @@\n- a\n+ A\n  b\n  c\n@@ line 8 @@\n  h\n  i\n+ new\n  j",
            Diff.Hunks(before, before.Replace("a\n", "A\n").Replace("i\n", "i\nnew\n")));
        Assert.Equal("@@ line 1 @@\n- a\n- b", Diff.Hunks("a\nb\n", ""));
        Assert.Equal("", Diff.Hunks("a\r\nb\r\n", "a\nb\n"));
    }
}
