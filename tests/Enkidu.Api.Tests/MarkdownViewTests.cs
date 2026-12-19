using Enkidu.Cli;
using Enkidu.Cli.Live;

namespace Enkidu.Api.Tests;

public sealed class MarkdownViewTests
{
    private static readonly Palette Plain = new(ColorDepth.None, unicode: true);
    private static readonly Palette Colored = new(ColorDepth.TrueColor, unicode: true);

    private static string[] Rows(string markdown, int width = 40) => [.. MarkdownView.Render(markdown, width, Plain)];

    [Fact]
    public void Marks_that_only_style_are_not_shown_and_a_paragraph_is_wrapped_to_the_width()
    {
        Assert.Equal(
            ["Title", "", "One two three four five", "six seven."],
            Rows("# Title\n\nOne **two** *three* `four` five six seven.", 24));
    }

    [Fact]
    public void A_word_wider_than_the_window_is_cut_where_the_row_ends()
    {
        Assert.Equal(["abcdefgh", "ijkl"], Rows("abcdefghijkl", 8));
    }

    [Fact]
    public void Lists_hang_their_text_under_the_first_word_and_numbers_go_on_from_where_the_list_started()
    {
        Assert.Equal(
            ["• first item that is long", "  enough to wrap", "• second", "  • nested"],
            Rows("- first item that is long enough to wrap\n- second\n  - nested", 26));
        Assert.Equal(["3. three", "4. four"], Rows("3. three\n4. four"));
    }

    [Fact]
    public void A_quote_has_a_bar_before_every_row()
    {
        Assert.Equal(["▎ quoted words that", "▎ wrap here", "▎", "▎ second"], Rows("> quoted words that wrap here\n>\n> second", 20).Select(row => row.TrimEnd()));
    }

    [Fact]
    public void Code_is_indented_named_by_its_language_and_never_reflowed()
    {
        Assert.Equal(
            ["csharp", "  var a = 1;", "    b();"],
            Rows("```csharp\nvar a = 1;\n  b();\n```"));
        Assert.Equal(["  0123456789", "  abcdef"], Rows("```\n0123456789abcdef\n```", 12));
    }

    [Fact]
    public void A_table_lines_up_its_columns_under_a_rule_and_shrinks_the_widest_to_fit()
    {
        Assert.Equal(
            ["Name │ Qty", "─────┼────", "pear │ 3", "plum │ 12"],
            Rows("| Name | Qty |\n|---|---|\n| pear | 3 |\n| plum | 12 |"));

        var narrow = Rows("| A | Text |\n|---|---|\n| x | the quick brown fox jumps over |", 20);
        Assert.All(narrow, row => Assert.True(Cells.Width(row) <= 20, row));
        Assert.True(narrow.Length > 3);
    }

    [Fact]
    public void A_link_shows_where_it_goes_and_a_picture_what_it_is_of()
    {
        Assert.Equal(["See the docs (https://example.com/a)"], Rows("See [the docs](https://example.com/a)", 60));
        Assert.Equal(["[image: a heron]"], Rows("![a heron](h.png)"));
        Assert.Equal(["https://example.com"], Rows("<https://example.com>"));
    }

    [Fact]
    public void Html_in_a_reply_is_text_and_cannot_steer_anything()
    {
        Assert.Equal(["<b>hi</b> there"], Rows("<b>hi</b> there"));
    }

    [Fact]
    public void Colors_follow_the_marks_and_are_closed_at_the_end_of_each_word_run()
    {
        var row = Assert.Single(MarkdownView.Render("a **bold** `code`", 40, Colored));

        Assert.Contains("\u001b[1mbold\u001b[0m", row);
        Assert.Contains("\u001b[38;2;78;168;200mcode\u001b[0m", row);
        Assert.EndsWith("\u001b[0m", row);
    }

    [Fact]
    public void A_bold_run_that_wraps_is_bold_on_both_rows()
    {
        var rows = MarkdownView.Render("**one two three four**", 12, Colored);

        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.Contains("\u001b[1m", row));
    }

    [Fact]
    public void Code_of_a_known_language_gets_colors_for_keywords_strings_numbers_and_comments()
    {
        var rows = MarkdownView.Render("```cs\nvar s = \"x\"; // c\nreturn 42;\n/* a\nb */\n```", 60, Colored);

        Assert.Contains("\u001b[38;2;46;158;91mvar\u001b[0m", rows[1]);
        Assert.Contains("\u001b[38;2;210;153;34m\"x\"\u001b[0m", rows[1]);
        Assert.Contains("\u001b[2;3m// c\u001b[0m", rows[1]);
        Assert.Contains("\u001b[38;2;78;168;200m42\u001b[0m;", rows[2]);
        Assert.Contains("\u001b[2;3m", rows[4]);
    }

    [Fact]
    public void Code_of_an_unknown_language_is_left_as_it_is()
    {
        var rows = MarkdownView.Render("```brainf\n+[->.<]\n```", 60, Colored);

        Assert.Equal("  +[->.<]", rows[1]);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(24)]
    [InlineData(60)]
    public void No_row_is_wider_than_the_window(int width)
    {
        const string Document = """
            # A heading that is rather long for a narrow window

            Some **bold and *nested italic* text** with a [link](https://example.com/a/very/long/address/indeed), `inline code` and ~~old~~.

            1. One
            2. Two that is long enough to wrap around
               - inner

            > A quote that goes on and on.

            | Column one | Column two |
            |---|---|
            | some cell | another cell |

            ```python
            print("a very long line of code that will not fit in a narrow window")
            ```

            ---
            """;

        Assert.All(MarkdownView.Render(Document, width, Plain), row => Assert.True(Cells.Width(row) <= Math.Max(width, 8), $"[{row}] {Cells.Width(row)}"));
        Assert.All(MarkdownView.Render(Document, width, Colored), row => Assert.True(Cells.Width(row) <= Math.Max(width, 8), row));
    }
}
