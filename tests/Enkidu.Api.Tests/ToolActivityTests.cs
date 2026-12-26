using Enkidu.Cli;

namespace Enkidu.Api.Tests;

public sealed class ToolActivityTests
{
    [Theory]
    [InlineData("read_file", """{"path":"C:\\work\\notes.txt"}""", "Reading notes.txt", "Read notes.txt")]
    [InlineData("edit_file", """{"path":"src/app.cs","old_text":"a","new_text":"b"}""", "Editing app.cs", "Edited app.cs")]
    [InlineData("shell", """{"command":"rm -rf /"}""", "Running a command", "Ran a command")]
    [InlineData("web_search", """{"query":"heron migration"}""", "Searching the web for “heron migration”", "Searched the web for “heron migration”")]
    [InlineData("web_fetch", """{"url":"https://example.com/a/b?c=d"}""", "Reading example.com", "Read example.com")]
    [InlineData("send_file", """{"path":"files/chat/report.pdf"}""", "Sending report.pdf", "Sent report.pdf")]
    [InlineData("delegate", """{"agent":"researcher","task":"x"}""", "Handing the work over to researcher", "Handed work over to researcher")]
    [InlineData("about_enkidu", """{"topic":"Tasks"}""", "Reading its guide on Tasks", "Read its guide on Tasks")]
    [InlineData("check_enkidu", "{}", "Checking how it is doing", "Checked how it is doing")]
    [InlineData("crunch_numbers", """{}""", "Using crunch numbers", "Used crunch numbers")]
    public void A_call_is_put_in_words_a_person_would_use(string tool, string arguments, string active, string done)
    {
        var activity = ToolActivity.Of(tool, arguments);

        Assert.Equal(active, activity.Active);
        Assert.Equal(done, activity.Done);
    }

    [Theory]
    [InlineData("read_file", "not json at all", "Reading a file")]
    [InlineData("read_file", """{"path":42}""", "Reading a file")]
    [InlineData("web_fetch", """{"url":"nonsense"}""", "Reading a web page")]
    [InlineData("web_search", "[]", "Searching the web")]
    public void Arguments_the_model_got_wrong_do_not_break_the_words(string tool, string arguments, string active) =>
        Assert.Equal(active, ToolActivity.Of(tool, arguments).Active);

    [Fact]
    public void A_long_subject_is_cut_and_kept_on_one_line()
    {
        var activity = ToolActivity.Of("web_search", "{\"query\":\"" + new string('x', 200) + "\\nmore\"}");

        Assert.DoesNotContain('\n', activity.Active);
        Assert.True(activity.Active.Length < 80);
    }

    [Fact]
    public void Calls_of_a_kind_are_counted_and_kinds_are_listed_in_the_order_they_came()
    {
        var calls = new[] { "read_file", "shell", "read_file", "read_file", "web_search" }
            .Select(tool => ToolActivity.Of(tool, "{}"));

        Assert.Equal("Read 3 files · Ran a command · Searched the web", ToolActivity.Summary(calls));
    }

    [Fact]
    public void One_call_of_a_kind_keeps_its_subject()
    {
        Assert.Equal("Read notes.txt · Ran a command", ToolActivity.Summary(
            [ToolActivity.Of("read_file", """{"path":"notes.txt"}"""), ToolActivity.Of("shell", """{"command":"ls"}""")]));
    }
}
