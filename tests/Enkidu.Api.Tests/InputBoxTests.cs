using Enkidu.Cli.Live;

namespace Enkidu.Api.Tests;

public sealed class InputBoxTests
{
    [Fact]
    public void Typing_and_deleting_work_on_whole_characters_not_halves_of_them()
    {
        var box = new InputBox();
        box.Insert("a😀é");
        box.Backspace();
        box.Backspace();

        Assert.Equal("a", box.Text);
        Assert.Equal(1, box.Caret);
    }

    [Fact]
    public void Pasted_text_keeps_its_tabs_and_line_breaks_as_line_feeds_and_loses_other_control_characters()
    {
        var box = new InputBox();
        box.Insert("a\tb\r\nc\rd\u001b[31me");

        Assert.Equal("a\tb\nc\nd[31me", box.Text);
    }

    [Fact]
    public void The_caret_moves_by_words_and_to_the_ends_of_the_line()
    {
        var box = new InputBox();
        box.Insert("one two\nthree four");
        box.WordLeft();
        Assert.Equal(14, box.Caret);
        box.LineStart();
        Assert.Equal(8, box.Caret);
        box.WordLeft();
        Assert.Equal(4, box.Caret);
        box.LineEnd();
        Assert.Equal(7, box.Caret);
        box.WordRight();
        Assert.Equal(13, box.Caret);
    }

    [Fact]
    public void Deleting_to_the_start_or_end_of_a_line_takes_the_line_break_when_the_caret_is_already_there()
    {
        var box = new InputBox();
        box.Insert("ab\ncd");
        box.LineStart();
        box.DeleteToLineStart();
        Assert.Equal("abcd", box.Text);

        box.LineEnd();
        box.DeleteToLineEnd();
        Assert.Equal("abcd", box.Text);
        box.Left();
        box.Left();
        box.DeleteToLineEnd();
        Assert.Equal("ab", box.Text);
    }

    [Fact]
    public void Deleting_the_word_before_the_caret_takes_the_white_space_before_it_too()
    {
        var box = new InputBox();
        box.Insert("one two  ");
        box.DeleteWordBack();

        Assert.Equal("one ", box.Text);
    }

    [Fact]
    public void Text_wraps_at_the_width_and_a_caret_after_a_full_row_starts_the_next_one()
    {
        var box = new InputBox();
        box.Insert("abcd");
        var layout = box.LayOut(4);

        Assert.Equal(["abcd", ""], layout.Rows.Select(row => row.Shown));
        Assert.Equal(1, layout.CaretRow);
        Assert.Equal(0, layout.CaretColumn);

        box.Insert("ef");
        layout = box.LayOut(4);
        Assert.Equal(["abcd", "ef"], layout.Rows.Select(row => row.Shown));
        Assert.Equal((1, 2), (layout.CaretRow, layout.CaretColumn));
    }

    [Fact]
    public void A_tab_is_drawn_as_four_spaces_and_counted_as_four_cells()
    {
        var box = new InputBox();
        box.Insert("\tx");
        var layout = box.LayOut(20);

        Assert.Equal("    x", layout.Rows[0].Shown);
        Assert.Equal(5, layout.CaretColumn);
    }

    [Fact]
    public void Up_and_down_keep_the_column_and_report_when_there_is_no_row_to_go_to()
    {
        var box = new InputBox();
        box.Insert("abcdef\nxy\nlonger line");

        Assert.True(box.MoveVertically(-1, 40));
        Assert.Equal(2 + 7, box.Caret);
        Assert.True(box.MoveVertically(-1, 40));
        Assert.Equal(2, box.Caret);
        Assert.False(box.MoveVertically(-1, 40));
        Assert.True(box.MoveVertically(1, 40));
        Assert.True(box.MoveVertically(1, 40));
        Assert.Equal(7 + 3 + 2, box.Caret);
        Assert.False(box.MoveVertically(1, 40));
    }

    [Fact]
    public void Earlier_messages_are_recalled_newest_first_and_the_draft_comes_back()
    {
        var box = new InputBox();
        box.Insert("first");
        box.Submit();
        box.Insert("second");
        box.Submit();
        box.Insert("draft");

        Assert.True(box.Recall(older: true));
        Assert.Equal("second", box.Text);
        Assert.True(box.Recall(older: true));
        Assert.Equal("first", box.Text);
        Assert.False(box.Recall(older: true));
        Assert.True(box.Recall(older: false));
        Assert.True(box.Recall(older: false));
        Assert.Equal("draft", box.Text);
        Assert.False(box.Recall(older: false));
    }

    [Fact]
    public void Submitting_hands_over_the_text_without_trailing_blank_lines_and_forgets_repeats_and_empties()
    {
        var box = new InputBox();
        box.Insert("same\n\n");
        Assert.Equal("same", box.Submit());
        box.Insert("same");
        box.Submit();
        box.Insert("   ");
        Assert.Equal("", box.Submit());

        Assert.True(box.Recall(older: true));
        Assert.Equal("same", box.Text);
        Assert.False(box.Recall(older: true));
    }

    [Fact]
    public void Editing_a_recalled_message_makes_it_the_users_own()
    {
        var box = new InputBox();
        box.Insert("sent");
        box.Submit();
        box.Recall(older: true);
        box.Insert("!");

        Assert.False(box.Recall(older: false));
        Assert.Equal("sent!", box.Text);
    }
}
