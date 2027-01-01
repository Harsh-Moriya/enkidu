using System.Globalization;
using System.Net.ServerSentEvents;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Agents;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;
using Enkidu.Core.Spaces;
using Enkidu.Core.Storage;
using Enkidu.Core.Telegram;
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
        ApprovalBroker approvals,
        ModelCatalog catalog,
        Func<string> defaultModel,
        ContextCompactor compactor,
        ImageFiles imageFiles,
        EnkiduPaths paths,
        Func<string?> chatFolderNow,
        Func<bool> canDraw,
        WebParts web)
    {
        app.MapPost(ApiV1.Conversations, IResult (CreateConversationRequest? request) =>
        {
            var space = SpaceLibrary.Find(paths, request?.SpaceId);
            if (request?.SpaceId is not null && space is null)
            {
                return ApiProblems.UnknownSpace();
            }

            var folder = request?.WorkingDirectory;
            if (folder is not null && !IsFolder(folder))
            {
                return Invalid("workingDirectory must be the full path of a folder on the service's computer.");
            }

            if (folder is null && space?.WorkingFolder is { } own)
            {
                if (!IsFolder(own))
                {
                    return Invalid($"The space {space.Name} has the working_folder {own}, which is not a folder on this computer. Fix {SpaceLibrary.FileName} or give a workingDirectory.");
                }

                folder = own;
            }
            else if (folder is null && space is not null)
            {
                // A space that names no folder keeps what its chats make among its files.
                folder = paths.FilesDirectoryOf(space.Name);
                Directory.CreateDirectory(folder);
            }
            else if (folder is null)
            {
                var chatFolder = chatFolderNow();
                // A client with no folder of its own, such as the phone or a CLI on another computer, still gets a place to work.
                if (chatFolder is not null && !IsFolder(chatFolder))
                {
                    return Invalid($"chats.working_folder in config.yaml is {chatFolder}, which is not a folder on this computer. Fix it or give a workingDirectory.");
                }

                folder = chatFolder ?? Path.Combine(paths.FilesDirectory, "chat");
                Directory.CreateDirectory(folder);
            }

            AgentDefinition? agent = null;
            if (request?.AgentId is { } wanted)
            {
                agent = AgentLibrary.ScanAll(paths).Agents.FirstOrDefault(listed => listed.Id == wanted);
                if (agent is null)
                {
                    return Invalid("agentId is not the id of an agent. GET /v1/agents lists them.");
                }

                if (agent.Space is { } home && home != space?.Name)
                {
                    return Invalid($"The agent {agent.Name} belongs to the space {home}, so the chat needs that space's spaceId.");
                }
            }
            else if (space?.Lead is { } lead)
            {
                // A lead that names no agent is reported by GET /v1/spaces, and the chat goes to the lead agent.
                agent = AgentLibrary.Scan(paths, space.Name).Agents.FirstOrDefault(listed => listed.Name == lead);
            }

            // The lead agent is recorded as none, so that its file can be replaced without leaving chats behind.
            return TypedResults.Created(
                (string?)null,
                conversations.Create(
                    space?.Id, folder is null ? null : Path.GetFullPath(folder), agent is { IsOrchestrator: false } ? agent.Id : null));
        });

        app.MapGet(ApiV1.Conversations, IResult (string? archived, string? query, int? limit, bool? subagents, Guid? spaceId, string? before) =>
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

            var place = before is null ? null : ListPlace.Parse(before);
            if (before is not null && place is null)
            {
                return Invalid("before must be the next of an earlier answer.");
            }

            try
            {
                // One more than asked for says whether there are more.
                var found = library.List(filter, query, most + 1, subagents ?? false, spaceId, place);
                return TypedResults.Ok(found.Count > most
                    ? new ConversationList([.. found.Take(most)], new ListPlace(found[most - 1].UpdatedAt, found[most - 1].Id).ToString())
                    : new ConversationList(found));
            }
            catch (ArgumentException)
            {
                return Invalid("query must hold a word to look for.");
            }
        });

        app.MapGet(ApiV1.ConversationRoute, async Task<IResult> (Guid conversationId, int? turns, Guid? before, CancellationToken cancellationToken) =>
        {
            if (turns is < 1 or > LongestList)
            {
                return Invalid($"turns must be from 1 to {LongestList}.");
            }

            if (library.Detail(conversationId, turns, before) is not { } detail)
            {
                return UnknownConversation(conversationId);
            }

            // What came earlier is read for its messages alone.
            if (before is not null)
            {
                return TypedResults.Ok(detail);
            }

            var (summary, settled) = conversations.UnsummarizedTurns(conversationId, null);
            var tokens = ContextCompactor.Estimate(null, [], summary, [.. settled.SelectMany(turn => turn.Messages)]);
            var window = await compactor.WindowAsync(detail.Summary.Model ?? defaultModel(), cancellationToken);
            return TypedResults.Ok(detail with { Context = new ContextUsage(tokens, window) });
        });

        app.MapPatch(ApiV1.ConversationRoute, async Task<IResult> (
            Guid conversationId, UpdateConversationRequest request, CancellationToken cancellationToken) =>
        {
            var title = request.Title?.Trim();
            if (title is not null && (title.Length is 0 or > LongestTitle || title.Any(char.IsControl)))
            {
                return Invalid($"title must be one line of text, from 1 to {LongestTitle} characters.");
            }

            if (library.Summary(conversationId) is not { } current)
            {
                return UnknownConversation(conversationId);
            }

            if (await ChoiceProblemAsync(request, current, catalog, defaultModel, cancellationToken) is { } problem)
            {
                return Invalid(problem);
            }

            if (library.Update(conversationId, title, request.Archived, request.Model, request.Reasoning) is not { } changed)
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

        app.MapPost(ApiV1.CompactRoute, async Task<IResult> (Guid conversationId, CancellationToken cancellationToken) =>
        {
            if (library.Detail(conversationId) is not { } detail)
            {
                return UnknownConversation(conversationId);
            }

            if (detail.Active is not null)
            {
                return ApiProblems.Result(
                    StatusCodes.Status409Conflict,
                    ErrorCodes.ConversationBusy,
                    "The conversation has a reply waiting or being written. Cancel it first.");
            }

            try
            {
                var done = await compactor.CompactAsync(conversationId, null, detail.Summary.Model ?? defaultModel(), cancellationToken);
                app.Logger.LogInformation(
                    "Conversation {ConversationId} compacted on request: {Turns} turns summarized", conversationId, done?.Turns ?? 0);
                return TypedResults.Ok(done is null
                    ? new CompactResult(false, 0, 0, 0)
                    : new CompactResult(true, done.Turns, done.TokensBefore, done.TokensAfter));
            }
            catch (ModelException failure)
            {
                return ApiProblems.Result(StatusCodes.Status502BadGateway, ErrorCodes.CompactionFailed, failure.Message);
            }
        });

        app.MapGet(ApiV1.ExportRoute, IResult (Guid conversationId) =>
            library.Detail(conversationId) is { } detail
                ? TypedResults.Text(ConversationExport.ToMarkdown(detail), "text/markdown; charset=utf-8")
                : UnknownConversation(conversationId));

        // Kept where Telegram keeps what it is sent, for the message that follows to name.
        app.MapPost(ApiV1.UploadRoute, async Task<IResult> (
            Guid conversationId, string? name, HttpContext context, CancellationToken cancellationToken) =>
        {
            if (library.Summary(conversationId) is not { } chat)
            {
                return UnknownConversation(conversationId);
            }

            if (chat.WorkingDirectory is not { } folder)
            {
                return Invalid("This chat has no folder to keep files in.");
            }

            if (context.Request.ContentLength is not { } length || length > ReceivedFile.Largest)
            {
                return ApiProblems.Result(
                    StatusCodes.Status413PayloadTooLarge,
                    ErrorCodes.InvalidRequest,
                    $"A file of at most {ReceivedFile.Largest / (1024 * 1024)} MB can be sent.");
            }

            var content = new byte[length];
            await context.Request.Body.ReadExactlyAsync(content, cancellationToken);
            try
            {
                var path = await ReceivedFiles.SaveAsync(folder, ReceivedFiles.SafeName(name), content, cancellationToken);
                return TypedResults.Ok(new ReceivedFile(ReceivedFiles.Note(path, length)));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return Invalid("That file could not be saved in the chat's folder.");
            }
        });

        app.MapPost(ApiV1.MessagesRoute, async Task<IResult> (
            Guid conversationId, PostMessageRequest request, HttpContext context, CancellationToken cancellationToken) =>
        {
            var content = request.Content ?? "";
            if (string.IsNullOrWhiteSpace(content) && request.Images is not { Count: > 0 })
            {
                return Invalid("content must not be empty.");
            }

            // The whole of a message goes to the model at every later step, and is stored and held in memory as it is.
            if (content.Length > PostMessageRequest.LongestContent)
            {
                return Invalid(string.Create(
                    CultureInfo.InvariantCulture,
                    $"This message is {content.Length:N0} characters, and the most is {PostMessageRequest.LongestContent:N0}. Save it as a file and name the file in your message."));
            }

            var (decoded, problem) = DecodeImages(request.Images ?? []);
            if (problem is not null)
            {
                return Invalid(problem);
            }

            var imageModel = string.IsNullOrWhiteSpace(request.ImageModel) ? null : request.ImageModel.Trim();
            if (imageModel is not null && (canDraw() ? ModelEndpoints.ImageModelProblem(imageModel) : "No image can be made, as OpenRouter has no key.") is { } undrawn)
            {
                return Invalid(undrawn);
            }

            if (library.Summary(conversationId) is not { } current)
            {
                return UnknownConversation(conversationId);
            }

            if (decoded.Count > 0 && await ImageRefusalAsync(current.Model ?? defaultModel(), catalog, cancellationToken) is { } refusal)
            {
                return Invalid(refusal);
            }

            // The files come first, so that a message is never stored with images that are not there.
            var saved = new List<StoredImage>();
            PostMessageResponse? posted;
            try
            {
                saved.AddRange(decoded.Select(image => imageFiles.Save(conversationId, image.MediaType, image.Data)));
                // Noted first, so that the turn cannot end before it is.
                web.FromApp[conversationId] = WebGate.DeviceOf(context) is not null;
                posted = conversations.PostMessage(conversationId, content, saved, imageModel);
            }
            catch
            {
                imageFiles.Remove(conversationId, saved);
                throw;
            }

            if (posted is null)
            {
                imageFiles.Remove(conversationId, saved);
                return UnknownConversation(conversationId);
            }

            app.Logger.LogInformation(
                "Queued turn {TurnId} in conversation {ConversationId} with {Images} images", posted.TurnId, conversationId, saved.Count);
            turns.Wake(conversationId);
            return TypedResults.Accepted((string?)null, posted);
        });

        app.MapGet(ApiV1.ImageRoute, IResult (Guid conversationId, Guid imageId) =>
            library.Image(conversationId, imageId) is { } image && imageFiles.Open(conversationId, image) is { } file
                ? TypedResults.Stream(file, image.MediaType)
                : ApiProblems.Result(
                    StatusCodes.Status404NotFound,
                    ErrorCodes.ImageNotFound,
                    $"There is no image {imageId} in conversation {conversationId}."));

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

        app.MapPost(ApiV1.ApprovalRoute, IResult (Guid conversationId, Guid approvalId, AnswerApprovalRequest request, HttpContext context) =>
        {
            if (request.Answer is not (ApprovalAnswers.Yes or ApprovalAnswers.No or ApprovalAnswers.YesForChat or ApprovalAnswers.Reply))
            {
                return Invalid("answer must be yes, no, yes_for_chat or reply.");
            }

            var text = request.Text?.Trim();
            if (request.Answer == ApprovalAnswers.Reply && (string.IsNullOrEmpty(text) || text.Length > ApprovalAnswers.LongestReply))
            {
                return Invalid($"text is required with a reply, up to {ApprovalAnswers.LongestReply} characters.");
            }

            if (request.Answer is ApprovalAnswers.Yes or ApprovalAnswers.YesForChat
                && approvals.NeedsPasskey(approvalId) && WebGate.LacksPasskey(context))
            {
                return WebGate.AsksPasskey();
            }

            switch (approvals.Answer(conversationId, approvalId, request.Answer, text))
            {
                case ApprovalOutcome.WrongAnswer:
                    return Invalid("A call is answered with yes, no or yes_for_chat, and a question with reply, or no to answer nothing.");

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

    // Decodes what was sent, believing each file's own bytes over the type it was declared as.
    private static (IReadOnlyList<(string MediaType, byte[] Data)> Images, string? Problem) DecodeImages(IReadOnlyList<ImageInput> sent)
    {
        if (sent.Count > ImageRules.MostPerMessage)
        {
            return ([], $"A message may carry at most {ImageRules.MostPerMessage} images.");
        }

        var decoded = new List<(string, byte[])>();
        foreach (var (image, index) in sent.Select((image, index) => (image, index + 1)))
        {
            // Base64 of the largest image is a third longer, so a longer string cannot be one that is allowed.
            if (image?.Data is not { } text)
            {
                return ([], $"Image {index} must have data.");
            }

            if (text.Length > ImageRules.MostBytes / 3 * 4 + 4)
            {
                return ([], $"Image {index} is larger than {ImageRules.MostBytes / (1024 * 1024)} MB.");
            }

            var bytes = new byte[text.Length / 4 * 3 + 3];
            if (!Convert.TryFromBase64String(text, bytes, out var length) || length == 0)
            {
                return ([], $"Image {index} must be the base64 of a file that is not empty.");
            }

            if (length > ImageRules.MostBytes)
            {
                return ([], $"Image {index} is larger than {ImageRules.MostBytes / (1024 * 1024)} MB.");
            }

            var data = bytes[..length];
            var type = ImageRules.MediaTypeOf(data);
            if (type is null)
            {
                return ([], $"Image {index} is not a PNG, JPEG, GIF or WebP file.");
            }

            if (type != image.MediaType)
            {
                return ([], $"Image {index} is declared as {image.MediaType} but is {type}.");
            }

            decoded.Add((type, data));
        }

        return (decoded, null);
    }

    // Why a model cannot be sent images, if it cannot. A model the catalog does not know or cannot reach is given them.
    private static async Task<string?> ImageRefusalAsync(string model, ModelCatalog catalog, CancellationToken cancellationToken) =>
        await catalog.FindAsync(model, cancellationToken) is (ModelLookup.Found, { AcceptsImages: false })
            ? $"{model} does not accept images. GET {ApiV1.Models} shows which models do."
            : null;

    // What is wrong with the model or reasoning level asked for, if anything. A catalog that cannot be reached checks nothing.
    private static async Task<string?> ChoiceProblemAsync(
        UpdateConversationRequest request,
        ConversationSummary current,
        ModelCatalog catalog,
        Func<string> defaultModel,
        CancellationToken cancellationToken)
    {
        if (request.Model is { Length: > 0 } model && await ModelEndpoints.ProblemAsync(model, catalog, cancellationToken) is { } wrong)
        {
            return wrong;
        }

        if (request.Reasoning is not { Length: > 0 } level)
        {
            return null;
        }

        if (!ReasoningLevels.All.Contains(level))
        {
            return $"reasoning must be one of {string.Join(", ", ReasoningLevels.All)}.";
        }

        var effective = request.Model switch
        {
            null => current.Model ?? defaultModel(),
            "" => defaultModel(),
            var named => named,
        };
        if (await catalog.FindAsync(effective, cancellationToken) is (ModelLookup.Found, { } info) && !info.Reasoning.Levels.Contains(level))
        {
            return info.Reasoning.Levels.Count == 0
                ? $"{effective} does not say which reasoning levels it accepts, so only its own default can be used."
                : $"{effective} accepts these reasoning levels: {string.Join(", ", info.Reasoning.Levels)}.";
        }

        return null;
    }

    private static IResult Invalid(string detail) =>
        ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, detail);

    private static bool IsFolder(string path) => Path.IsPathFullyQualified(path) && Directory.Exists(path);

    private static IResult UnknownConversation(Guid conversationId) => ApiProblems.Result(
        StatusCodes.Status404NotFound, ErrorCodes.ConversationNotFound, $"There is no conversation {conversationId}.");
}
