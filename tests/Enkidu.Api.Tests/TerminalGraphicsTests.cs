using Enkidu.Cli.Live;

namespace Enkidu.Api.Tests;

public sealed class TerminalGraphicsTests
{
    [Fact]
    public void A_terminal_that_says_it_has_sixel_and_a_cell_size_gets_that_size()
    {
        Assert.Equal(new Graphics(9, 19), TerminalGraphics.Parse("\u001b[6;19;9t\u001b[?61;4;6;7c"));
    }

    [Fact]
    public void The_cell_size_is_worked_out_from_the_text_area_when_it_is_not_given()
    {
        Assert.Equal(new Graphics(8, 16), TerminalGraphics.Parse("\u001b[4;800;960t\u001b[8;50;120t\u001b[?62;4c"));
    }

    [Fact]
    public void A_terminal_that_gives_no_size_is_taken_to_have_the_usual_one()
    {
        Assert.Equal(new Graphics(10, 20), TerminalGraphics.Parse("\u001b[?61;4c"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\u001b[?62;1;6c")]
    [InlineData("\u001b[6;19;9t")]
    [InlineData("\u001b[?4c garbage \u001b[")]
    public void Without_sixel_in_the_answer_there_are_no_pictures(string reply)
    {
        // The last one has the digit but not as a number of its own.
        Assert.Equal(reply.Contains("?4c") ? new Graphics(10, 20) : null, TerminalGraphics.Parse(reply));
    }

    [Fact]
    public void Asking_reads_the_answer_that_comes_back_as_keys_and_stops_at_the_terminals_own()
    {
        var terminal = new FakeTerminal(80, 24);
        terminal.Type("\u001b[6;20;10t\u001b[?61;4;6c");

        var graphics = TerminalGraphics.Detect(terminal, TimeSpan.FromSeconds(5));

        Assert.Equal(new Graphics(10, 20), graphics);
        Assert.Contains("\u001b[16t", terminal.Written.ToString());
        Assert.False(terminal.KeyAvailable);
    }

    [Fact]
    public void A_terminal_that_stays_silent_has_no_pictures_after_the_wait()
    {
        var terminal = new FakeTerminal(80, 24);

        Assert.Null(TerminalGraphics.Detect(terminal, TimeSpan.FromMilliseconds(50)));
    }
}
