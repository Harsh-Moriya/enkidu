using Enkidu.Core.Conversations;

namespace Enkidu.Core.Tests;

public sealed class ConversationTitlesTests
{
    [Theory]
    [InlineData("Roasting a pumpkin", "Roasting a pumpkin")]
    [InlineData("  \"Roasting a pumpkin.\"  ", "Roasting a pumpkin")]
    [InlineData("“Quoted”", "Quoted")]
    [InlineData("# **Heading style**", "Heading style")]
    [InlineData("\n\n  First line  \nSecond line", "First line")]
    [InlineData("Too   many\tspaces", "Too many spaces")]
    [InlineData("Escape \u001b[31mcodes", "Escape [31mcodes")]
    public void An_answer_becomes_one_clean_line(string answer, string expected) =>
        Assert.Equal(expected, ConversationTitles.Clean(answer));

    [Theory]
    [InlineData("")]
    [InlineData("   \n  ")]
    [InlineData("\"\"")]
    [InlineData("...")]
    public void An_answer_with_nothing_in_it_is_no_title(string answer) => Assert.Null(ConversationTitles.Clean(answer));

    [Fact]
    public void A_long_title_is_cut_and_never_inside_a_character()
    {
        var plain = ConversationTitles.Clean(new string('a', 200))!;
        var emoji = ConversationTitles.Clean(new string('a', 79) + "\U0001F600tail")!;

        Assert.Equal(ConversationTitles.LongestTitle, plain.Length);
        Assert.Equal(new string('a', 79), emoji);
    }
}
