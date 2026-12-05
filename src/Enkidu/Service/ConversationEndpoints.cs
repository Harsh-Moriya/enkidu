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
    public static void MapConversations(this WebApplication app, ConversationStore conversations, EventLog events, TurnRunner turns)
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
