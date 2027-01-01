using System.Text;
using Enkidu.Contracts;
using Enkidu.Core.Mcp;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Conversations;

/// <summary>Answers a turn: asks the model, runs the tools it calls and asks again, until it answers in words.</summary>
/// <param name="conversations">Where each step is stored as it happens.</param>
/// <param name="model">Writes the replies.</param>
/// <param name="tools">What the model may call.</param>
/// <param name="approvals">Decides whether each call may go ahead.</param>
/// <param name="instructions">Gives the system prompt as it is now, for a conversation's working folder, the agent answering, its space and the model.</param>
/// <param name="compactor">Summarizes earlier turns when the prompt nears the model's window; null never does.</param>
/// <param name="acceptsImages">Says whether a model, by id, can be sent images; null sends them to every model. A model that cannot is given each image as a line of text.</param>
/// <param name="scopes">Gives the agent and space a turn is answered in, whose tools, reasoning and instructions apply to it; null gives the lead agent with every tool, in no space.</param>
/// <param name="phonePaired">Says whether a phone is paired, without which a turn is not offered <c>send_file</c>; null never offers it.</param>
/// <param name="canDraw">Says whether pictures can be made now, without which a turn is not offered <c>create_image</c>; null never offers it.</param>
/// <param name="canNotify">Says whether the user can be messaged now, without which a turn is not offered <c>notify_user</c>; null never offers it.</param>
/// <param name="canHandOver">Says whether a turn has anyone to hand work to, without which it is not offered the tool; null never offers it.</param>
/// <param name="customTools">Makes the user's own tools for a turn, as they are now; null offers none.</param>
/// <param name="sandbox">Says how a turn's programs are confined; null runs them as they are.</param>
/// <param name="spendStop">Says, for a chat and the model about to be asked, why no more calls may be made, or null when they may; null never stops one.</param>
/// <param name="inRun">Says whether a chat belongs to a task run that is going, or to work handed on from one; null says no.</param>
public sealed class AgentLoop(
    ConversationStore conversations,
    IChatModel model,
    ToolRegistry tools,
    ApprovalBroker approvals,
    Func<string?, TurnScope, string, string> instructions,
    ContextCompactor? compactor = null,
    Func<string, CancellationToken, Task<bool>>? acceptsImages = null,
    Func<QueuedTurn, TurnScope>? scopes = null,
    UsageLog? usage = null,
    Func<TurnScope, bool>? canHandOver = null,
    Func<TurnScope, IReadOnlyList<Tool>>? customTools = null,
    Func<TurnScope, SandboxRule>? sandbox = null,
    Func<Guid, string, string?>? spendStop = null,
    Func<Guid, bool>? inRun = null,
    Func<Guid, bool>? inReview = null,
    Func<bool>? phonePaired = null,
    Func<bool>? canDraw = null,
    Func<bool>? canNotify = null)
{
    /// <summary>How often a model is asked within one turn before it is taken to be going nowhere.</summary>
    internal const int MostSteps = 25;

    // A review reads many chats, one call each, so it is given more.
    internal const int MostReviewSteps = 80;

    /// <summary>Completes the turn with the model's answer.</summary>
    /// <exception cref="ModelException">No answer could be had.</exception>
    public async Task AnswerAsync(Guid conversationId, QueuedTurn turn, string modelId, CancellationToken cancellationToken)
    {
        var given = scopes?.Invoke(turn) ?? TurnScope.Lead;
        var scope = given with
        {
            InRun = inRun?.Invoke(conversationId) == true,
            Review = given.Review || inReview?.Invoke(conversationId) == true,
        };
        var agent = scope.Agent;
        var prompt = instructions(turn.WorkingDirectory, scope, modelId);
        // A restricted agent still has load_skill, since the prompt lists the skills and tells it to use them, the guide and the
        // check, which the prompt tells it to use before it speaks of itself or of what went wrong, memory and
        // knowledge, which ask the user before they save anything, and spawn, whose sub-agent can do nothing the agent cannot.
        // It reads and writes only the knowledge it is allowed, for the same reason as the skills.
        List<Tool> custom = [.. customTools?.Invoke(scope) ?? []];
        HashSet<string> offered =
        [
            .. agent.Tools ?? tools.Definitions.Select(definition => definition.Name).Concat(custom.Select(tool => tool.Definition.Name)),
            LoadSkillTool.Name,
            AboutTool.Name,
            CheckTool.Name,
            MemoryTool.Name,
            SpawnTool.Name,
            ReadKnowledgeTool.Name,
            KnowledgeTool.Name,
            SuggestTool.Name,
        ];
        if (agent.Knowledge is { Count: 0 })
        {
            offered.Remove(ReadKnowledgeTool.Name);
            offered.Remove(KnowledgeTool.Name);
        }

        // Whoever has servers is given the tool that starts them, whatever tools the agent is limited to.
        if (custom.Exists(tool => tool.Definition.Name == UseServerTool.Name))
        {
            offered.Add(UseServerTool.Name);
        }
        // A sub-agent does its one job: it starts no other, and saves nothing for later.
        if (scope.SubAgent)
        {
            offered.Remove(SpawnTool.Name);
            offered.Remove(MemoryTool.Name);
            offered.Remove(KnowledgeTool.Name);
            offered.Remove(SignInTool.Name);
        }

        // What is noticed waits for a person to read it, so only a chat with one suggests: a run or a sub-agent has no one to show.
        if (!scope.Interactive && !scope.Review)
        {
            offered.Remove(SuggestTool.Name);
        }

        // A person in the chat or a task run can be asked: work handed on in a chat answers to the agent that gave it, and a sub-agent does one job.
        if (scope.Interactive || (scope.InRun && !scope.SubAgent))
        {
            offered.Add(AskUserTool.Name);
        }
        else
        {
            offered.Remove(AskUserTool.Name);
        }

        // Whether the agent can hand work over is said by delegates_to, not by its list of tools.
        if (canHandOver?.Invoke(scope) == true)
        {
            offered.Add(DelegateTool.Name);
        }
        else
        {
            offered.Remove(DelegateTool.Name);
        }

        // Without a phone the tool could only fail.
        if (phonePaired?.Invoke() != true)
        {
            offered.Remove(SendFileTool.Name);
        }

        if (canNotify?.Invoke() != true)
        {
            offered.Remove(NotifyUserTool.Name);
        }

        // Without a key the tool could only fail. A message that chose a picture's model asks for the tool, whatever the agent is given.
        var imageModel = conversations.ImageModelOf(turn.TurnId);
        if (canDraw?.Invoke() != true)
        {
            offered.Remove(CreateImageTool.Name);
        }
        else if (imageModel is not null)
        {
            offered.Add(CreateImageTool.Name);
        }

        // Spaces and agents are managed by the user's own agents, in talk with the user: handed work cannot ask what is
        // wanted, and a chat whose space cannot be had is not known to be outside every space.
        if (agent.Space is not null || scope.Caller is not null || scope.Incomplete)
        {
            offered.Remove(ManageTool.Name);
        }

        // Reading the user's chats is for the review alone, and the review has these four tools whatever its agent is given.
        if (scope.Review)
        {
            offered.IntersectWith([SuggestTool.Name, ReadKnowledgeTool.Name, LoadSkillTool.Name]);
            offered.Add(ReadChatsTool.Name);
        }
        else
        {
            offered.Remove(ReadChatsTool.Name);
        }

        // Asked once, as a turn has one model: it decides what read_file may return as well as what the history holds.
        var sendsImages = acceptsImages is null || await acceptsImages(modelId, cancellationToken);
        var context = new ToolContext(
            turn.WorkingDirectory,
            sendsImages,
            offered,
            agent.Name,
            usage is null ? null : (purpose, model, spent) => usage.Record(conversationId, turn.TurnId, purpose, model, spent),
            scope.Space?.Name,
            agent.Space,
            Extra: custom,
            Sandbox: sandbox?.Invoke(scope),
            Knowledge: agent.Knowledge,
            ConversationId: conversationId,
            Suggested: (id, subject) => conversations.AnnounceSuggestion(conversationId, new SuggestionCreatedData(turn.TurnId, id, subject)),
            Review: scope.Review,
            ImageModel: imageModel,
            AddTools: loaded =>
            {
                // A server's tools are listed from the next step on; a tool made again takes the place of its old self.
                foreach (var tool in loaded)
                {
                    custom.RemoveAll(existing => existing.Definition.Name == tool.Definition.Name);
                    custom.Add(tool);
                    offered.Add(tool.Definition.Name);
                }
            });
        var (summary, history) = conversations.Prompt(conversationId, turn.TurnId);
        var messages = history.Select(message => sendsImages ? message : message.WithImagesAsText()).ToList();
        var window = 0;
        var cannotShrink = compactor is null;
        for (var step = 1; ; step++)
        {
            // Asked before each call, so that a run is over its limit by at most one call.
            if (spendStop?.Invoke(conversationId, modelId) is { } stopped)
            {
                throw new ModelException(TurnErrorCodes.SpendingLimit, stopped);
            }

            var definitions = tools.DefinitionsFor(offered, custom);
            if (!cannotShrink)
            {
                window = window == 0 ? await compactor!.WindowAsync(modelId, cancellationToken) : window;
                if (ContextCompactor.IsFull(ContextCompactor.Estimate(prompt, definitions, summary, messages), window))
                {
                    // Once nothing more can be folded, the turn goes on without asking again at every step.
                    if (await compactor!.CompactAsync(conversationId, turn.TurnId, modelId, cancellationToken) is null)
                    {
                        cannotShrink = true;
                    }
                    else
                    {
                        (summary, history) = conversations.Prompt(conversationId, turn.TurnId);
                        messages = [.. history.Select(message => sendsImages ? message : message.WithImagesAsText())];
                    }
                }
            }

            var messageId = Guid.CreateVersion7();
            var text = new StringBuilder();
            var calls = new List<ToolCall>();
            ReplyEnd? end = null;
            var request = new ModelRequest(modelId, ContextCompactor.WithSummary(prompt, summary), [.. messages], definitions) { Reasoning = turn.Reasoning ?? agent.Reasoning, Cache = true };
            await foreach (var output in model.ReplyAsync(request, cancellationToken))
            {
                switch (output)
                {
                    case ReplyText { Text: var piece }:
                        text.Append(piece);
                        conversations.AppendReplyChunk(conversationId, new MessageDeltaData(messageId, turn.TurnId, piece));
                        break;

                    case ReplyToolCall { Call: var call }:
                        calls.Add(call);
                        break;

                    case ReplyEnd last:
                        end = last;
                        break;
                }
            }

            var reply = new MessageData(messageId, turn.TurnId, MessageRoles.Assistant, text.ToString());
            if (calls.Count == 0)
            {
                if (text.Length == 0)
                {
                    throw new ModelException(
                        TurnErrorCodes.EmptyReply, $"The model returned no text (finish reason: {end?.FinishReason ?? "none"}).");
                }

                conversations.CompleteTurn(conversationId, reply, end?.Usage);
                return;
            }

            conversations.CompleteStep(conversationId, reply, calls, end?.Usage);
            var mostSteps = scope.Review ? MostReviewSteps : MostSteps;
            if (step == mostSteps)
            {
                throw new ModelException(
                    TurnErrorCodes.StepLimit, $"The model was still calling tools after {mostSteps} steps, so the turn was ended.");
            }

            messages.Add(new ModelMessage(MessageRoles.Assistant, reply.Content) { ToolCalls = calls });
            foreach (var call in calls)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var resultId = Guid.CreateVersion7();
                conversations.StartTool(conversationId, new ToolStartedData(turn.TurnId, call.Id, call.Name, call.Arguments));
                var result = await tools.RunAsync(
                    call,
                    context with { HandOff = new HandOffCall(conversationId, turn, scope, call.Id, modelId) },
                    resultId,
                    (intent, token) => approvals.PermitAsync(conversationId, turn.TurnId, scope, call, intent, token),
                    cancellationToken);
                conversations.CompleteTool(
                    conversationId,
                    new ToolCompletedData(resultId, turn.TurnId, call.Id, call.Name, result.Failed, result.Output),
                    result.Images);
                messages.Add(ToolMessage.ForModel(
                    resultId,
                    call.Id,
                    call.Name,
                    result.Output,
                    [.. (result.Images ?? []).Select(image => new ModelImage(image.MediaType, image.Data.Length, () => image.Data))]));
            }
        }
    }
}
