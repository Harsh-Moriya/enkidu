using Enkidu.Contracts;
using Enkidu.Core.Mcp;
using Enkidu.Core.Tools;
using ModelContextProtocol.Protocol;

namespace Enkidu.Core.Tests;

public sealed class McpResultTests
{
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private static TextContentBlock Words(string text) => new() { Text = text };

    private static CallToolResult Result(params ContentBlock[] content) => new() { Content = content };

    [Fact]
    public void Blocks_of_words_are_put_on_lines_of_their_own()
    {
        var output = McpResult.Of("stub", Result(Words("one"), Words("two"), Words("three")));

        Assert.Equal(("one\ntwo\nthree", null), (output.Text, output.Images));
    }

    [Fact]
    public void An_image_is_passed_on_when_its_bytes_are_one_and_the_type_the_server_gave_is_not_believed()
    {
        var output = McpResult.Of("stub", Result(Words("Here."), ImageContentBlock.FromBytes(Png, "image/jpeg")));

        Assert.Equal("Here.", output.Text);
        var image = Assert.Single(output.Images!);
        Assert.Equal("image/png", image.MediaType);
        Assert.Equal(Png, image.Data);
    }

    [Fact]
    public void An_image_that_is_not_a_picture_the_model_can_be_shown_is_said_and_left_out()
    {
        var output = McpResult.Of("stub", Result(ImageContentBlock.FromBytes("not a picture"u8.ToArray(), "image/png")));

        Assert.Equal("[An image the model cannot be shown: 13 bytes of image/png.]", output.Text);
        Assert.Null(output.Images);
    }

    [Fact]
    public void An_image_is_passed_on_at_the_most_bytes_and_said_to_be_too_big_above_them()
    {
        byte[] Image(int length) => [.. Png, .. new byte[length - Png.Length]];

        var atLimit = McpResult.Of("stub", Result(ImageContentBlock.FromBytes(Image(ImageRules.MostBytes), "image/png")));
        var over = McpResult.Of("stub", Result(ImageContentBlock.FromBytes(Image(ImageRules.MostBytes + 1), "image/png")));

        Assert.Single(atLimit.Images!);
        Assert.Null(over.Images);
        Assert.StartsWith("[An image the model cannot be shown: 5242881 bytes", over.Text);
    }

    [Fact]
    public void A_resource_is_its_words_or_a_note_and_a_link_and_other_content_are_noted()
    {
        var output = McpResult.Of(
            "stub",
            Result(
                new EmbeddedResourceBlock { Resource = new TextResourceContents { Uri = "file:///a.txt", Text = "inside" } },
                new EmbeddedResourceBlock { Resource = new BlobResourceContents { Uri = "file:///b.bin", MimeType = "application/zip", Blob = Convert.FromBase64String("AAEC") } },
                new ResourceLinkBlock { Uri = "file:///c", Name = "report" },
                new ResourceLinkBlock { Uri = "file:///d", Name = "" },
                new AudioContentBlock { Data = Convert.FromBase64String("AAEC"), MimeType = "audio/wav" }));

        Assert.Equal(
            "inside\n[A resource that is not text: file:///b.bin, application/zip.]\n[A link to file:///c, report.]\n[A link to file:///d.]\n[Content of the kind audio, which cannot be shown.]",
            output.Text);
    }

    [Fact]
    public void A_result_with_only_structured_content_gives_it_as_it_is()
    {
        var output = McpResult.Of("stub", new CallToolResult { Content = [], StructuredContent = System.Text.Json.JsonElement.Parse("""{"total":3}""") });

        Assert.Equal("""{"total":3}""", output.Text);
    }

    [Fact]
    public void Structured_content_is_left_out_when_there_are_words_or_an_image()
    {
        var withWords = McpResult.Of("stub", new CallToolResult { Content = [Words("said")], StructuredContent = System.Text.Json.JsonElement.Parse("{}") });
        var withImage = McpResult.Of(
            "stub", new CallToolResult { Content = [ImageContentBlock.FromBytes(Png, "image/png")], StructuredContent = System.Text.Json.JsonElement.Parse("""{"a":1}""") });

        Assert.Equal("said", withWords.Text);
        Assert.Equal("", withImage.Text);
        Assert.Single(withImage.Images!);
    }

    [Fact]
    public void A_result_with_nothing_in_it_says_so()
    {
        Assert.Equal("(No output.)", McpResult.Of("stub", Result()).Text);
        Assert.Equal("(No output.)", McpResult.Of("stub", Result(Words(""))).Text);
    }

    [Fact]
    public void A_reported_error_is_a_failure_with_what_it_said_or_that_it_said_nothing()
    {
        var said = Assert.Throws<ToolException>(() => McpResult.Of("stub", new CallToolResult { IsError = true, Content = [Words("no"), Words("way")] }));
        var silent = Assert.Throws<ToolException>(() => McpResult.Of("stub", new CallToolResult { IsError = true, Content = [] }));

        Assert.Equal("The MCP server stub reported an error:\nno\nway", said.Message);
        Assert.Equal("The MCP server stub reported an error:\n(It said nothing more.)", silent.Message);
    }
}
