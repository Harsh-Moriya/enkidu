using System.Text.Json.Nodes;
using Enkidu.Contracts;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tests;

public sealed class ClaudeFramesTests
{
    [Fact]
    public void Only_the_last_user_message_is_to_be_answered()
    {
        var frames = Frames(
            new ModelMessage(MessageRoles.User, "one"),
            new ModelMessage(MessageRoles.Assistant, "two"),
            new ModelMessage(MessageRoles.User, "three"));

        Assert.Equal(["user", "assistant", "user"], frames.Select(frame => (string)frame["type"]!));
        Assert.Equal([false, null, null], frames.Select(frame => frame["shouldQuery"]?.GetValue<bool>()));
        Assert.Equal("three", frames[2]["message"]!["content"]![0]!["text"]!.GetValue<string>());
        Assert.Equal(["user", "assistant", "user"], frames.Select(frame => (string)frame["message"]!["role"]!));
        Assert.Equal("text", frames[0]["message"]!["content"]![0]!["type"]!.GetValue<string>());
    }

    [Fact]
    public void Messages_of_one_role_in_a_row_are_one_frame_and_a_tool_result_is_read_as_the_users()
    {
        var frames = Frames(
            new ModelMessage(MessageRoles.User, "look"),
            new ModelMessage(MessageRoles.Assistant, "") { ToolCalls = [new ToolCall("c1", "read_file", "{\"path\":\"a\"}")] },
            new ModelMessage(MessageRoles.Tool, "contents") { ToolCallId = "c1" },
            new ModelMessage(MessageRoles.User, "thanks"));

        Assert.Equal(["user", "assistant", "user"], frames.Select(frame => (string)frame["type"]!));
        Assert.Equal(
            "[Asked for the tool read_file with {\"path\":\"a\"}]",
            frames[1]["message"]!["content"]![0]!["text"]!.GetValue<string>());
        var last = frames[2]["message"]!["content"]!.AsArray();
        Assert.Equal(["contents", "thanks"], last.Select(block => block!["text"]!.GetValue<string>()));
    }

    [Fact]
    public void The_text_of_an_assistant_message_comes_before_its_tool_calls_on_a_line_of_their_own()
    {
        var frames = Frames(
            new ModelMessage(MessageRoles.User, "look"),
            new ModelMessage(MessageRoles.Assistant, "Checking") { ToolCalls = [new ToolCall("c1", "read_file", "{}")] },
            new ModelMessage(MessageRoles.User, "and?"));

        Assert.Equal("Checking\n[Asked for the tool read_file with {}]", frames[1]["message"]!["content"]![0]!["text"]!.GetValue<string>());
    }

    [Fact]
    public void Images_go_as_base64_blocks_after_the_text_and_an_empty_text_is_left_out()
    {
        var png = TestImages.Png;
        var frames = Frames(new ModelMessage(MessageRoles.User, "") { Images = [new ModelImage("image/png", png.Length, () => png)] });

        var block = Assert.Single(frames[0]["message"]!["content"]!.AsArray())!;
        Assert.Equal("image", block["type"]!.GetValue<string>());
        Assert.Equal("base64", block["source"]!["type"]!.GetValue<string>());
        Assert.Equal("image/png", block["source"]!["media_type"]!.GetValue<string>());
        Assert.Equal(png, Convert.FromBase64String(block["source"]!["data"]!.GetValue<string>()));
    }

    [Fact]
    public void A_conversation_that_ends_with_the_assistant_is_cut_back_to_the_last_user_message()
    {
        var frames = Frames(new ModelMessage(MessageRoles.User, "one"), new ModelMessage(MessageRoles.Assistant, "two"));

        Assert.Equal("user", Assert.Single(frames)["type"]!.GetValue<string>());
        Assert.Null(frames[0]["shouldQuery"]);
    }

    private static List<JsonNode> Frames(params ModelMessage[] messages) =>
        [.. ClaudeFrames.Build(messages).Select(frame => JsonNode.Parse(frame)!)];
}
