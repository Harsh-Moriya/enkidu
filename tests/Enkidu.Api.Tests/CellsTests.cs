using Enkidu.Cli.Live;

namespace Enkidu.Api.Tests;

public sealed class CellsTests
{
    [Theory]
    [InlineData("hello", 5)]
    [InlineData("日本語", 6)]
    [InlineData("a😀b", 4)]
    [InlineData("e\u0301", 1)]
    [InlineData("\u001b[1;32mgreen\u001b[0m", 5)]
    [InlineData("\u001b]8;;https://example.com\u0007link\u001b]8;;\u0007", 4)]
    [InlineData("\u001b]8;;https://example.com\u001b\\link\u001b]8;;\u001b\\", 4)]
    [InlineData("🇸🇪", 2)]
    public void Text_takes_the_cells_it_shows_and_styling_takes_none(string text, int cells) =>
        Assert.Equal(cells, Cells.Width(text));

    [Fact]
    public void Plain_drops_the_sequences_that_style_and_link()
    {
        Assert.Equal("a link b", Cells.Plain("a \u001b[4m\u001b]8;;x\u0007link\u001b]8;;\u0007\u001b[0m b"));
    }

    [Fact]
    public void A_line_wraps_at_spaces_and_keeps_its_line_breaks()
    {
        Assert.Equal(["one two", "three", "", "four"], Cells.Wrap("one two three\n\nfour", 8));
    }

    [Fact]
    public void A_word_wider_than_a_row_is_cut_where_the_row_ends()
    {
        Assert.Equal(["abcd", "efgh", "ij"], Cells.Wrap("abcdefghij", 4));
    }

    [Fact]
    public void The_indentation_of_a_line_is_kept_on_the_rows_that_continue_it()
    {
        Assert.Equal(["  one two", "  three"], Cells.Wrap("  one two three", 10));
    }

    [Fact]
    public void Wide_characters_are_not_split_across_rows()
    {
        Assert.Equal(["日本", "語"], Cells.Break("日本語", 5));
    }

    [Fact]
    public void Truncating_marks_the_cut_and_leaves_short_text_alone()
    {
        Assert.Equal("abc…", Cells.Truncate("abcdefg", 4));
        Assert.Equal("abc", Cells.Truncate("abc", 4));
    }
}
