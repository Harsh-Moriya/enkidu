using System.Collections.Concurrent;
using Enkidu.Contracts;
using Enkidu.Core.Accounts;
using Enkidu.Core.Mcp;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Conversations;

public enum ApprovalOutcome
{
    /// <summary>The answer was taken.</summary>
    Recorded,

    /// <summary>Someone answered first, or the turn ended.</summary>
    AlreadyResolved,

    /// <summary>The conversation has no such approval.</summary>
    Unknown,

    /// <summary>The answer does not fit what was asked: words for a call, or a yes for a question.</summary>
    WrongAnswer,
}

/// <summary>Decides whether a tool call may go ahead, asking the user and waiting when their policy says to.</summary>
/// <param name="conversations">Where the questions and answers are stored.</param>
/// <param name="policy">What the user's policy says about a tool for a turn's agent and space, as it stands now.</param>
/// <param name="time">The clock the wait limit is measured on.</param>
/// <param name="limit">How long a question may wait, given the chat a person started that it belongs to; null waits as long as it takes.</param>
/// <param name="waiting">Told of each question that starts waiting, given the same chat; what it gives is disposed when the question is settled.</param>
public sealed class ApprovalBroker(
    ConversationStore conversations, Func<string, TurnScope, bool, bool, Ruling> policy, TimeProvider time, Func<Guid, TimeSpan?> limit,
    Func<Guid, IDisposable?>? waiting = null)
{
    /// <summary>What the model is told when a call was not answered in time.</summary>
    internal const string NobodyAnswered = "Nobody answered in time, so this call was declined.";

    /// <summary>What the model is told when its question was not answered in time.</summary>
    internal const string NoAnswer = "Nobody answered in time. Go on without an answer, or say in your last message what you could not do.";

    private const string NotAnswering = "The user chose not to answer.";

    private const string Declined = "The user declined this call.";

    private readonly ConcurrentDictionary<Guid, (TaskCompletionSource<Reply> Answer, bool CanGrant, bool IsQuestion, bool NeedsPasskey, QuestionChoices? Choices)> _waiting = new();

    /// <summary>Whether the question is still waiting in this service for an answer.</summary>
    public bool IsWaiting(Guid approvalId) => _waiting.ContainsKey(approvalId);

    /// <summary>Whether allowing the tool for the rest of the chat applies to a question; true for one that is not waiting here.</summary>
    public bool CanGrant(Guid approvalId) => !_waiting.TryGetValue(approvalId, out var waiting) || waiting.CanGrant;

    /// <summary>The answers a waiting question offers; null when it offers none.</summary>
    public QuestionChoices? ChoicesOf(Guid approvalId) => _waiting.TryGetValue(approvalId, out var waiting) ? waiting.Choices : null;

    /// <summary>Whether a yes to the waiting question takes the passkey where it comes from the web app.</summary>
    public bool NeedsPasskey(Guid approvalId) => _waiting.TryGetValue(approvalId, out var waiting) && waiting.NeedsPasskey;

    /// <summary>Waits for an answer, if one is needed, for as long as the question's limit allows, which may be as long as it takes.</summary>
    /// <returns>Null when the call may go ahead, otherwise why not, written for the model.</returns>
    /// <exception cref="ModelException">The policy cannot be read, so the turn cannot go on.</exception>
    public async Task<string?> PermitAsync(
        Guid conversationId, Guid turnId, TurnScope scope, ToolCall call, ToolIntent intent, CancellationToken cancellationToken)
    {
        var (rule, file) = Rule(call.Name, scope, ownFiles: scope.InRun && intent.InOwnFiles, intent.AllowedUnlessListed);
        if (rule == ToolRule.Deny)
        {
            return $"The user's policy does not allow {call.Name} ({file}).";
        }

        // Mail and files are other people's words, and one of them could have the model send what it read somewhere.
        if (intent.CarriesOut && HasReadAnAccount(conversationId))
        {
            intent = intent with
            {
                Summary = $"{intent.Summary}\n\nAsked because this chat has read from one of your accounts.",
                MustAsk = true,
                AskEvenIfGranted = true,
            };
        }

        // A question is its own asking, so a policy that says ask puts it once and not twice.
        if ((rule == ToolRule.Allow && !intent.MustAsk) || call.Name == ApprovalTools.AskUser
            || (!intent.AskEvenIfGranted && conversations.HasGrant(conversationId, call.Name)))
        {
            return null;
        }

        var reply = await WaitAsync(conversationId, turnId, scope, call.Id, call.Name, intent.Summary, !intent.AskEvenIfGranted, cancellationToken, intent.NeedsPasskey);
        return reply.Expired ? NobodyAnswered : reply.Allowed ? null : Declined;
    }

    /// <summary>Puts a question to the user in words, and waits for the answer for as long as the question's limit allows.</summary>
    /// <returns>What the model is told: the answer, or that there was none.</returns>
    public async Task<string> AskAsync(
        Guid conversationId, Guid turnId, TurnScope scope, string callId, string question, QuestionChoices? choices, CancellationToken cancellationToken)
    {
        var reply = await WaitAsync(conversationId, turnId, scope, callId, ApprovalTools.AskUser, question, canGrant: false, cancellationToken, choices: choices);
        return reply.Expired ? NoAnswer : reply.Allowed ? $"The user answered: {reply.Text}" : NotAnswering;
    }

    private async Task<Reply> WaitAsync(
        Guid conversationId,
        Guid turnId,
        TurnScope scope,
        string callId,
        string tool,
        string summary,
        bool canGrant,
        CancellationToken cancellationToken,
        bool needsPasskey = false,
        QuestionChoices? choices = null)
    {
        var root = conversations.RootOf(conversationId, turnId);
        var wait = limit(root);
        var approvalId = Guid.CreateVersion7();
        var answer = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Listed before anyone can hear of it, so that even the quickest answer finds it.
        _waiting[approvalId] = (answer, canGrant, tool == ApprovalTools.AskUser, needsPasskey, choices);
        try
        {
            // Work handed over says who is asking, as the question is read in another agent's chat.
            conversations.RequestApproval(
                conversationId,
                new ApprovalRequestedData(approvalId, turnId, callId, tool, summary, scope.Caller is null ? null : scope.Agent.QualifiedName)
                {
                    CanGrant = canGrant,
                    Choices = choices,
                });
            using var aside = waiting?.Invoke(root);
            if (wait is null)
            {
                return await answer.Task.WaitAsync(cancellationToken);
            }

            try
            {
                return await answer.Task.WaitAsync(wait.Value, time, cancellationToken);
            }
            catch (TimeoutException)
            {
                // An answer that came as the time ran out has been recorded, and its result is about to be set.
                return conversations.ExpireApproval(approvalId) ? new Reply(Allowed: false, Expired: true) : await answer.Task;
            }
        }
        finally
        {
            _waiting.TryRemove(approvalId, out _);
        }
    }

    /// <summary>Takes the user's answer, if it is the first, and lets the waiting turn go on.</summary>
    /// <param name="conversationId">The conversation that asked.</param>
    /// <param name="approvalId">What was asked.</param>
    /// <param name="answer">One of <see cref="ApprovalAnswers"/>.</param>
    /// <param name="text">The words of an answer to a question.</param>
    public ApprovalOutcome Answer(Guid conversationId, Guid approvalId, string answer, string? text = null)
    {
        var known = _waiting.TryGetValue(approvalId, out var waiting);
        if (known && !(waiting.IsQuestion ? answer is ApprovalAnswers.Reply or ApprovalAnswers.No : answer is ApprovalAnswers.Yes or ApprovalAnswers.YesForChat or ApprovalAnswers.No))
        {
            return ApprovalOutcome.WrongAnswer;
        }

        // A grant would allow the tool's other calls for the rest of the chat, which a question asked every time never offers.
        if (known && !waiting.CanGrant && answer == ApprovalAnswers.YesForChat)
        {
            answer = ApprovalAnswers.Yes;
        }

        var outcome = conversations.AnswerApproval(conversationId, approvalId, answer);
        if (outcome == ApprovalOutcome.Recorded && known)
        {
            waiting.Answer.TrySetResult(new Reply(answer != ApprovalAnswers.No, text));
        }

        return outcome;
    }

    /// <summary>What was asked: whether a call may go ahead, or a question the agent needs answered in words.</summary>
    private readonly record struct Reply(bool Allowed, string? Text = null, bool Expired = false);

    private bool HasReadAnAccount(Guid conversationId) => conversations.ToolsUsedIn(conversationId).Any(
        tool => AccountService.All.Any(service => tool.StartsWith(service.Server + McpConfig.Separator, StringComparison.Ordinal)));

    private Ruling Rule(string tool, TurnScope scope, bool ownFiles, bool allowedUnlessListed)
    {
        try
        {
            return policy(tool, scope, ownFiles, allowedUnlessListed);
        }
        catch (InvalidDataException problem)
        {
            throw new ModelException(TurnErrorCodes.InvalidPolicy, problem.Message);
        }
    }
}
