using System.CommandLine;
using Enkidu.Client;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary><c>enkidu answer</c>: the words that answer a question an agent asked.</summary>
internal static class AnswerCommand
{
    private const int FewestIdCharacters = 4;

    public static Command Create(Installation installation)
    {
        var id = new Argument<string>("id") { Description = "The question, as \"enkidu approvals\" lists it: its id, or at least 4 characters of the end of it." };
        var words = new Argument<string[]>("answer") { Description = "What to tell the agent, or the number of an option it offers.", Arity = ArgumentArity.OneOrMore };
        var answer = new Command("answer", "Answer a question that an agent asked and is waiting for.") { id, words };
        answer.SetAction(async (result, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var question = Find(await service.ListPendingApprovalsAsync(CancellationToken.None), result.GetValue(id)!);
            var taken = await service.AnswerApprovalAsync(
                question.ConversationId, question.ApprovalId, ApprovalAnswers.Reply, CancellationToken.None, 
                NumberedOptions.Answer(question.Choices, string.Join(' ', result.GetValue(words)!)));
            Console.Out.WriteLine(taken ? "Answered." : "It was answered already, or the run is over.");
            return taken ? 0 : 1;
        });
        return answer;
    }

    /// <exception cref="ServiceException">Nothing is waiting under that id, or it is not a question, or the text fits several.</exception>
    internal static PendingApproval Find(PendingApprovalList waiting, string text)
    {
        text = text.Trim();
        var ending = text.Replace("-", "", StringComparison.Ordinal).ToLowerInvariant();
        if (ending.Length < FewestIdCharacters || !ending.All(char.IsAsciiHexDigit))
        {
            throw new ServiceException($"\"{text}\" is not a question id. Give the id from \"enkidu approvals\", or at least {FewestIdCharacters} characters of its end.");
        }

        var matching = waiting.Items.Where(item => item.ApprovalId.ToString("N").EndsWith(ending, StringComparison.Ordinal)).ToArray();
        return matching switch
        {
            [{ Kind: PendingKinds.Question } only] => only,
            [var only] => throw new ServiceException(
                $"That is a call waiting for approval, not a question. Carry on with its chat to answer it: enkidu --resume {ChatListing.ShortId(only.ConversationId)}."),
            [] => throw new ServiceException($"No question waiting has an id ending in {text}. \"enkidu approvals\" lists them."),
            _ => throw new ServiceException($"{matching.Length} questions have ids ending in {text}. Give more of the id."),
        };
    }
}
