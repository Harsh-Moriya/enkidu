using System.Globalization;
using System.Net.ServerSentEvents;
using Enkidu.Contracts;
using Enkidu.Core.Conversations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Enkidu.Service;

internal static class ConversationEndpoints
{
    private const int DefaultListLength = 50;

    private const int LongestList = 1000;

    private const int LongestTitle = 200;

    public static void MapConversations(
        this WebApplication app,
        ConversationStore conversations,
        ConversationLibrary library,
        EventLog events,
        TurnRunner turns,
        ApprovalBroker approvals)
    {
        app.MapPost(ApiV1.Conversations, IResult (CreateConversationRequest? request) =>
        {
            var folder = request?.WorkingDirectory;
            if (folder is not null && !(Path.IsPathFullyQualified(folder) && Directory.Exists(folder)))
            {
                return Invalid("workingDirectory must be the full path of a folder on the service's computer.");
            }

            return TypedResults.Created(
                (string?)null, conversations.Create(request?.SpaceId, folder is null ? null : Path.GetFullPath(folder)));
        });

        app.MapGet(ApiV1.Conversations, IResult (string? archived, string? query, int? limit) =>
        {
            var filter = archived ?? ArchiveFilters.Exclude;
            if (filter is not (ArchiveFilters.Exclude or ArchiveFilters.Only or ArchiveFilters.All))
            {
                return Invalid("archived must be exclude, only or all.");
            }

            var most = limit ?? DefaultListLength;
            if (most is < 1 or > LongestList)
            {
                return Invalid($"limit must be from 1 to {LongestList}.");
            }

            try
            {
                return TypedResults.Ok(new ConversationList(library.List(filter, query, most)));
            }
            catch (ArgumentException)
            {
                return Invalid("query must hold a word to look for.");
            }
        });

        app.MapGet(ApiV1.ConversationRoute, IResult (Guid conversationId) =>
            library.Detail(conversationId) is { } detail ? TypedResults.Ok(detail) : UnknownConversation(conversationId));

        app.MapPatch(ApiV1.ConversationRoute, IResult (Guid conversationId, UpdateConversationRequest request) =>
        {
            var title = request.Title?.Trim();
            if (title is not null && (title.Length is 0 or > LongestTitle || title.Any(char.IsControl)))
            {
                return Invalid($"title must be one line of text, from 1 to {LongestTitle} characters.");
            }

            if (library.Update(conversationId, title, request.Archived) is not { } changed)
            {
                return UnknownConversation(conversationId);
            }

            app.Logger.LogInformation("Conversation {ConversationId} updated", conversationId);
            return TypedResults.Ok(changed);
        });

        app.MapDelete(ApiV1.ConversationRoute, IResult (Guid conversationId) =>
        {
            switch (library.Delete(conversationId))
            {
                case DeleteOutcome.Unknown:
                    return UnknownConversation(conversationId);

                case DeleteOutcome.Busy:
                    return ApiProblems.Result(
                        StatusCodes.Status409Conflict,
                        ErrorCodes.ConversationBusy,
                        "The conversation has a reply waiting or being written. Cancel it first.");

                default:
                    app.Logger.LogInformation("Conversation {ConversationId} deleted", conversationId);
                    return TypedResults.NoContent();
            }
        });

        app.MapGet(ApiV1.ExportRoute, IResult (Guid conversationId) =>
            library.Detail(conversationId) is { } detail
                ? TypedResults.Text(ConversationExport.ToMarkdown(detail), "text/markdown; charset=utf-8")
                : UnknownConversation(conversationId));

        app.MapPost(ApiV1.MessagesRoute, (Guid conversationId, PostMessageRequest request) =>
        {
            if (string.IsNullOrWhiteSpace(request.Content))
            {
                return Invalid("content must not be empty.");
            }

            if (conversations.PostMessage(conversationId, request.Content) is not { } posted)
            {
                return UnknownConversation(conversationId);
            }

            app.Logger.LogInformation("Queued turn {TurnId} in conversation {ConversationId}", posted.TurnId, conversationId);
            turns.Wake(conversationId);
            return TypedResults.Accepted((string?)null, posted);
        });

        app.MapPost(ApiV1.CancelTurnRoute, async Task<IResult> (Guid conversationId, Guid turnId) =>
        {
            if (!conversations.HasTurn(conversationId, turnId))
            {
                return ApiProblems.Result(
                    StatusCodes.Status404NotFound,
                    ErrorCodes.TurnNotFound,
                    $"There is no turn {turnId} in conversation {conversationId}.");
            }

            app.Logger.LogInformation("Cancel asked for turn {TurnId} in conversation {ConversationId}", turnId, conversationId);
            await turns.CancelAsync(conversationId, turnId);
            return TypedResults.Accepted((string?)null);
        });

        app.MapPost(ApiV1.ApprovalRoute, IResult (Guid conversationId, Guid approvalId, AnswerApprovalRequest request) =>
        {
            if (request.Answer is not (ApprovalAnswers.Yes or ApprovalAnswers.No or ApprovalAnswers.YesForChat))
            {
                return Invalid("answer must be yes, no or yes_for_chat.");
            }

            switch (approvals.Answer(conversationId, approvalId, request.Answer))
            {
                case ApprovalOutcome.Unknown:
                    return ApiProblems.Result(
                        StatusCodes.Status404NotFound,
                        ErrorCodes.ApprovalNotFound,
                        $"There is no approval {approvalId} in conversation {conversationId}.");

                case ApprovalOutcome.AlreadyResolved:
                    return ApiProblems.Result(
                        StatusCodes.Status409Conflict,
                        ErrorCodes.ApprovalResolved,
                        "The approval was already answered, or its turn is over.");

                default:
                    app.Logger.LogInformation(
                        "Approval {ApprovalId} in conversation {ConversationId} answered {Answer}",
                        approvalId,
                        conversationId,
                        request.Answer);
                    return TypedResults.NoContent();
            }
        });

        app.MapGet(ApiV1.EventsRoute, (
            Guid conversationId,
            long? after,
            [FromHeader(Name = "Last-Event-ID")] string? lastEventId,
            HttpResponse response,
            CancellationToken cancellationToken) =>
        {
            // A reconnecting event stream repeats its first address, so the header is the newer position.
            var seen = after ?? 0;
            if ((lastEventId is not null && !long.TryParse(lastEventId, NumberStyles.None, CultureInfo.InvariantCulture, out seen))
                || seen < 0)
            {
                return Invalid("Last-Event-ID and after must be an event number, 0 or higher.");
            }

            return conversations.Exists(conversationId)
                ? TypedResults.ServerSentEvents(Frames(response, events.FollowAsync(conversationId, seen, cancellationToken)))
                : UnknownConversation(conversationId);
        });
    }

    private static async IAsyncEnumerable<SseItem<ConversationEvent>> Frames(
        HttpResponse response, IAsyncEnumerable<ConversationEvent> events)
    {
        // The result sets the stream's headers but sends nothing until the first event,
        // which would leave a client waiting on a quiet conversation unsure that it is connected.
        await response.Body.FlushAsync(response.HttpContext.RequestAborted);
        await foreach (var entry in events)
        {
            yield return new SseItem<ConversationEvent>(entry, entry.Type)
            {
                EventId = entry.Seq.ToString(CultureInfo.InvariantCulture),
            };
        }
    }

    private static IResult Invalid(string detail) =>
        ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, detail);

    private static IResult UnknownConversation(Guid conversationId) => ApiProblems.Result(
        StatusCodes.Status404NotFound, ErrorCodes.ConversationNotFound, $"There is no conversation {conversationId}.");
}
