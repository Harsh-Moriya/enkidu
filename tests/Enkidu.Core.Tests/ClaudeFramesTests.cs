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

    [Fact]
    public void With_tools_a_call_is_a_tool_use_block_and_its_result_the_tool_result_block_that_the_next_user_turn_starts_with()
    {
        var frames = Build(
            new ModelMessage(MessageRoles.User, "look"),
            new ModelMessage(MessageRoles.Assistant, "On it") { ToolCalls = [new ToolCall("a.1", "read_file", "{\"path\":\"x\"}"), new ToolCall("b", "web_fetch", "not json")] },
            new ModelMessage(MessageRoles.Tool, "first") { ToolCallId = "a.1" },
            new ModelMessage(MessageRoles.Tool, "second") { ToolCallId = "b" },
            new ModelMessage(MessageRoles.User, "thanks"));

        Assert.Equal(["user", "assistant", "user"], frames.Select(frame => (string)frame["type"]!));
        var assistant = frames[1]["message"]!["content"]!.AsArray();
        Assert.Equal(["text", "tool_use", "tool_use"], assistant.Select(block => (string)block!["type"]!));
        Assert.Equal("On it", (string)assistant[0]!["text"]!);
        Assert.Equal(("a_1", "mcp__enkidu__read_file", "x"), ((string)assistant[1]!["id"]!, (string)assistant[1]!["name"]!, (string)assistant[1]!["input"]!["path"]!));
        // An argument text that is not JSON cannot be sent as the call's input, which must be an object.
        Assert.Empty(assistant[2]!["input"]!.AsObject());
        var user = frames[2]["message"]!["content"]!.AsArray();
        Assert.Equal(["tool_result", "tool_result", "text"], user.Select(block => (string)block!["type"]!));
        Assert.Equal(("a_1", "first"), ((string)user[0]!["tool_use_id"]!, (string)user[0]!["content"]!));
        Assert.Equal("b", (string)user[1]!["tool_use_id"]!);
    }

    [Fact]
    public void A_result_with_no_words_says_so_as_the_api_wants_something_in_it()
    {
        var frames = Build(
            new ModelMessage(MessageRoles.User, "look"),
            new ModelMessage(MessageRoles.Assistant, "") { ToolCalls = [new ToolCall("c", "shell", "{}")] },
            new ModelMessage(MessageRoles.Tool, "") { ToolCallId = "c" });

        Assert.Equal("(no output)", (string)frames[2]["message"]!["content"]![0]!["content"]!);
    }

    [Fact]
    public void A_result_with_pictures_is_sent_as_text_and_image_blocks_inside_the_tool_result()
    {
        var png = TestImages.Png;
        var frames = Build(
            new ModelMessage(MessageRoles.User, "look"),
            new ModelMessage(MessageRoles.Assistant, "") { ToolCalls = [new ToolCall("c", "read_file", "{}")] },
            new ModelMessage(MessageRoles.Tool, "a picture") { ToolCallId = "c", Images = [new ModelImage("image/png", png.Length, () => png)] });

        var content = frames[2]["message"]!["content"]![0]!["content"]!.AsArray();
        Assert.Equal(["text", "image"], content.Select(block => (string)block!["type"]!));
        Assert.Equal("a picture", (string)content[0]!["text"]!);
        Assert.Equal(png, Convert.FromBase64String((string)content[1]!["source"]!["data"]!));
    }

    [Fact]
    public void A_result_no_call_asked_for_is_told_as_text_as_the_api_refuses_a_result_without_its_call()
    {
        var frames = Build(
            new ModelMessage(MessageRoles.User, "look"),
            new ModelMessage(MessageRoles.Tool, "stray") { ToolCallId = "unknown" });

        var blocks = frames[0]["message"]!["content"]!.AsArray();
        Assert.Equal([("text", "look"), ("text", "stray")], blocks.Select(block => ((string)block!["type"]!, (string)block["text"]!)));
    }

    private static List<JsonNode> Build(params ModelMessage[] messages) =>
        [.. ClaudeFrames.Build(messages, withTools: true).Select(frame => JsonNode.Parse(frame)!)];

    private static List<JsonNode> Frames(params ModelMessage[] messages) =>
        [.. ClaudeFrames.Build(messages, withTools: false).Select(frame => JsonNode.Parse(frame)!)];
}
