using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tools;

/// <summary>The tool <c>ask_user</c>: a question put to the user, with answers to choose from where there are some, which waits for the answer.</summary>
public static class AskUserTool
{
    public const string Name = ApprovalTools.AskUser;

    private const int LongestQuestion = 4000;

    private const int FewestOptions = 2;

    private const int MostOptions = 4;

    // What a button on a phone has room for.
    private const int LongestLabel = 60;

    private const int LongestDetail = 200;

    private static readonly ToolDefinition Definition = new(
        Name,
        "Asks the user a question and waits for the answer, which comes back in words. Use it only when the answer is the "
        + "user's to give, changes what you do next, and cannot be told from what they said or looked up. Otherwise decide, and "
        + "say what you decided. Never use it to ask whether to go on, to ask for leave to call a tool, which is asked for by itself, "
        + "or to offer more once you are done. Where the likely answers can be named, give two to four as options, which the "
        + "user picks with a tap. Write the question to stand on its own: the user may read it on a phone, without this "
        + "conversation. If nobody answers in time you are told so: then go on without the answer, or say in your last message "
        + "what you could not do.",
        JsonElement.Parse(
            """
            {
              "type": "object",
              "properties": {
                "question": { "type": "string", "description": "What you need to know, complete in itself." },
                "options": {
                  "type": "array",
                  "minItems": 2,
                  "maxItems": 4,
                  "description": "The likely answers, the one you would pick first. Leave out one such as Other: the user can always write their own.",
                  "items": {
                    "type": "object",
                    "properties": {
                      "label": { "type": "string", "description": "The answer, in one to five words." },
                      "detail": { "type": "string", "description": "What choosing it means, in a short line. Only if the label does not say it." }
                    },
                    "required": ["label"]
                  }
                },
                "several": { "type": "boolean", "description": "True if more than one option can be chosen." }
              },
              "required": ["question"]
            }
            """));

    public static Tool Create(ApprovalBroker approvals) => new(
        Definition,
        (arguments, _) =>
        {
            // Looked at before anything is asked, so that the model hears of a mistake and the user does not.
            Choices(arguments);
            return new ToolIntent(Asked(arguments));
        },
        async (arguments, context, cancellationToken) =>
        {
            var call = context.HandOff!;
            return await approvals.AskAsync(call.ConversationId, call.Turn.TurnId, call.Scope, call.CallId, Asked(arguments), Choices(arguments), cancellationToken);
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

    private static QuestionChoices? Choices(JsonElement arguments)
    {
        if (!arguments.TryGetProperty("options", out var given) || given.ValueKind == JsonValueKind.Null
            || (given.ValueKind == JsonValueKind.Array && given.GetArrayLength() == 0))
        {
            return null;
        }

        if (given.ValueKind != JsonValueKind.Array || given.GetArrayLength() is < FewestOptions or > MostOptions)
        {
            throw new ToolException($"options must be a list of {FewestOptions} to {MostOptions} answers. For a question with no such answers, leave it out.");
        }

        QuestionOption[] options = [.. given.EnumerateArray().Select(Option)];
        return options.DistinctBy(option => option.Label, StringComparer.OrdinalIgnoreCase).Count() < options.Length
            ? throw new ToolException("Two options have the same label.")
            : new QuestionChoices(options, arguments.TryGetProperty("several", out var several) && several.ValueKind == JsonValueKind.True);
    }

    private static QuestionOption Option(JsonElement given)
    {
        if (given.ValueKind != JsonValueKind.Object)
        {
            throw new ToolException("Each option must be an object with a label.");
        }

        var label = OnOneLine(ToolArguments.Text(given, "label", "the answer, in a few words"));
        var detail = given.TryGetProperty("detail", out var said) && said.ValueKind == JsonValueKind.String ? OnOneLine(said.GetString()!) : "";
        return label.Length is 0 or > LongestLabel || detail.Length > LongestDetail
            ? throw new ToolException($"An option's label must be 1 to {LongestLabel} characters, and its detail at most {LongestDetail}.")
            : new QuestionOption(label, detail.Length == 0 ? null : detail);
    }

    private static string OnOneLine(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
