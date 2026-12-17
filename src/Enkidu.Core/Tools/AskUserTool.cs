using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tools;

/// <summary>The tool <c>ask_user</c>: a question put to the user by an agent of a task run, which waits for the answer.</summary>
public static class AskUserTool
{
    public const string Name = ApprovalTools.AskUser;

    private const int LongestQuestion = 4000;

    private static readonly ToolDefinition Definition = new(
        Name,
        "Asks the user a question and waits for the answer, which comes back in words. Use it only for something that "
        + "only the user can tell you and that you cannot go on without. Write the question to stand on its own: the user "
        + "may read it on a phone, without this conversation. If nobody answers in time you are told so: then go on without "
        + "the answer, or say in your last message what you could not do.",
        JsonElement.Parse(
            """
            {
              "type": "object",
              "properties": {
                "question": { "type": "string", "description": "What you need to know, complete in itself." }
              },
              "required": ["question"]
            }
            """));

    public static Tool Create(ApprovalBroker approvals) => new(
        Definition,
        (arguments, _) => new ToolIntent(Asked(arguments)),
        async (arguments, context, cancellationToken) =>
        {
            var call = context.HandOff!;
            return await approvals.AskAsync(call.ConversationId, call.Turn.TurnId, call.Scope, call.CallId, Asked(arguments), cancellationToken);
        });

    private static string Asked(JsonElement arguments)
    {
        var question = ToolArguments.Text(arguments, "question", "what you need to know").Trim();
        return question.Length switch
        {
            0 => throw new ToolException("question is required: what you need to know."),
            > LongestQuestion => throw new ToolException($"The question is too long: it may be {LongestQuestion} characters, and this is {question.Length}."),
            _ => question,
        };
    }
}
