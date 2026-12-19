using Enkidu.Cli;
using Enkidu.Cli.Live;

namespace Enkidu.Api.Tests;

/// <summary>What a chat prints above the box: replies as Markdown, set apart from other lines.</summary>
public sealed class ChatScreenLiveTests : IAsyncLifetime
{
    private readonly FakeTerminal _terminal = new(40, 20);
    private readonly LiveScreen _live;
    private readonly ChatScreen _screen;

    public ChatScreenLiveTests()
    {
        _live = new LiveScreen(_terminal, new Palette(ColorDepth.None, unicode: true));
        _screen = new ChatScreen(_live);
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _live.DisposeAsync();

    private string[] Printed()
    {
        _live.Flush();
        return [.. _terminal.Everything.TakeWhile(row => !row.StartsWith('─'))];
    }

    [Fact]
    public async Task An_earlier_chat_is_read_again_with_the_users_words_behind_a_bar_and_replies_as_Markdown()
    {
        await _screen.UserAsync("What is **this**?");
        await _screen.ReplyAsync("It is a *heron*.\n\n- tall\n- grey");
        await _screen.HintAsync("(note)");
        await _screen.ReplyAsync("Done.");

        Assert.Equal(
            ["▌ What is **this**?", "It is a heron.", "", "• tall", "• grey", "", "(note)", "", "Done."],
            Printed());
    }

    [Fact]
    public async Task Hints_that_follow_each_other_are_not_spread_out_and_a_blank_line_stays_one()
    {
        await _screen.HintAsync("one");
        await _screen.HintAsync("two");
        await _screen.LineAsync();
        await _screen.LineAsync("plain **text** is not Markdown");

        Assert.Equal(["one", "two", "", "plain **text** is not Markdown"], Printed());
    }

    [Fact]
    public async Task A_reply_that_is_stopped_part_way_is_printed_as_far_as_it_got()
    {
        await _screen.WriteAsync("Half of a **bol", CancellationToken.None);
        _screen.EndReply();

        Assert.Equal(["Half of a **bol"], Printed());
    }

    [Fact]
    public async Task Text_a_model_sends_cannot_steer_the_terminal()
    {
        await _screen.ReplyAsync("Hello \u001b[2J\u001b]0;pwned\u0007 there");

        var row = Assert.Single(Printed());

        Assert.StartsWith("Hello", row);
        Assert.EndsWith("there", row);
        Assert.DoesNotContain('\u001b', row);
        Assert.False(_terminal.Written.ToString().Contains("pwned\u0007", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_question_about_a_change_colors_what_is_removed_and_what_is_added()
    {
        var terminal = new FakeTerminal(60, 20);
        await using var live = new LiveScreen(terminal, new Palette(ColorDepth.TrueColor, unicode: true));
        var screen = new ChatScreen(live);

        screen.Panel("edit_file asks for your approval", ["Edit a.txt", "@@ line 2 @@", "  one", "- two", "+ 2", "+ 3"]);
        live.Flush();

        var written = terminal.Written.ToString();
        Assert.Contains("\u001b[38;2;229;83;75m- two\u001b[0m", written);
        Assert.Contains("\u001b[38;2;63;185;80m+ 2\u001b[0m", written);
        Assert.Contains("\u001b[38;2;63;185;80m+2\u001b[0m \u001b[38;2;229;83;75m-1\u001b[0m", written);
        Assert.Contains("▎ Edit a.txt", terminal.Everything);
    }
}
