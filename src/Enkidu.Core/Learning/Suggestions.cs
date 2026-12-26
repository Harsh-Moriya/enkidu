using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Agents;
using Enkidu.Core.Changes;
using Enkidu.Core.Knowledge;
using Enkidu.Core.Spaces;
using Enkidu.Core.Storage;
using Enkidu.Core.Team;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Learning;

/// <summary>
/// What is asked for. Only text can be suggested: never a model, tools, delegation, lead or working folder, so that a
/// suggestion cannot widen what an agent may do.
/// </summary>
/// <param name="Kind">One of <see cref="ChangeKinds"/>.</param>
/// <param name="Action">Memory: add, replace or remove. Knowledge: add or update. Skill: create or edit. Agent and space: edit.</param>
/// <param name="Target">Memory: user, agent or space. Knowledge: the document's path. Skill and space: the name. Agent: not used.</param>
/// <param name="AgentId">The agent whose memory or file it is; null for the lead agent. Kept by id, so a rename in between loses nothing.</param>
/// <param name="Text">A memory line, a document's text, or instructions.</param>
/// <param name="Match">Part of the one memory line to replace or remove.</param>
/// <param name="Description">A description, for a document, skill, agent or space.</param>
public sealed record SuggestedChange(
    string Kind, string Action, string? Target = null, Guid? AgentId = null, string? Text = null, string? Match = null, string? Description = null);

/// <summary>One that waits or was turned down about the same place as a change being suggested.</summary>
/// <param name="Status">Waiting or rejected.</param>
/// <param name="Text">What it would write, or failing that the description or the line it names.</param>
/// <param name="Note">What the user said when turning it down.</param>
public sealed record AlikeSuggestion(Guid Id, string Status, string Subject, string? Text, string? Note);

/// <summary>
/// Nothing was added, as others wait or were turned down about the same place. Whoever suggests reads them and says whether
/// theirs is another thing.
/// </summary>
public sealed class AlikeSuggestionsException(IReadOnlyList<AlikeSuggestion> alike) : Exception("Others are about the same place.")
{
    public IReadOnlyList<AlikeSuggestion> Alike { get; } = alike;
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SuggestedChange))]
internal sealed partial class SuggestedChangeJson : JsonSerializerContext;

/// <summary>
/// Changes Enkidu thought of, kept until the user answers. A suggestion is the request, not the result: what it would do is
/// worked out from the files as they are each time it is shown, and again when it is approved, so that a file that has
/// changed since is never written over. Approving goes through the same editors as any change, and is recorded as one.
/// </summary>
public sealed class Suggestions(
    Database database, EnkiduPaths paths, ChangeLog changes, TeamEditor team, KnowledgeEditor knowledge, TimeProvider time)
{
    internal const int MostWaiting = 30;

    internal const int LongestSubject = 200;

    internal const int LongestReason = 1000;

    internal const int LongestNote = 500;

    internal const int MostRejectedShown = 20;

    internal const string NotReplaceable = "replaces must be the id of a waiting suggestion about the same place, as suggest listed it.";

    private const string Columns =
        "s.id, s.kind, s.space_id, s.subject, s.request, s.reason, s.conversation_id, v.title AS conversation_title, s.status, s.note, s.change_id, s.created_at, s.decided_at";

    private const string From = "suggestions s LEFT JOIN conversations v ON v.id = s.conversation_id";

    // Two suggestions at once could both find the list not full, or neither find the other.
    private static readonly Lock Adding = new();

    /// <summary>Puts a change in the list.</summary>
    /// <param name="spaceId">The space it is made in; for a space, and for an agent or skill of a space, what it is about decides.</param>
    /// <param name="knowledgeAllowed">The top-level knowledge folders the suggesting agent may use; null for all.</param>
    /// <param name="beside">Whether it is added even when others wait or were turned down about the same place.</param>
    /// <param name="replaces">A waiting one about the same place that this rewrites, keeping its id; null to add.</param>
    /// <exception cref="TeamException">The change cannot be made now, is there already, or the list is full.</exception>
    /// <exception cref="AlikeSuggestionsException">Others are about the same place, and it was not to be added beside them.</exception>
    public SuggestionInfo Add(
        SuggestedChange change, string subject, string reason, Guid? spaceId, ChangeOrigin origin, IReadOnlyList<string>? knowledgeAllowed = null,
        bool beside = true, Guid? replaces = null)
    {
        subject = subject.Trim();
        reason = reason.Trim();
        if (subject.Length is 0 or > LongestSubject || subject.Contains('\n'))
        {
            throw Invalid($"subject must be one line of at most {LongestSubject} characters.");
        }

        if (reason.Length is 0 or > LongestReason)
        {
            throw Invalid($"reason must be from 1 to {LongestReason} characters.");
        }

        change = change with
        {
            Target = Trimmed(change.Target), Text = Trimmed(change.Text), Match = Trimmed(change.Match), Description = Trimmed(change.Description),
        };
        if (change.Kind is ChangeKinds.Agent or ChangeKinds.Skill or ChangeKinds.Space && change.Text?.Length > ManageTool.LongestInstructions)
        {
            throw Invalid($"text can be at most {ManageTool.LongestInstructions} characters.");
        }

        if (replaces is { } waiting && Load(waiting) is { Status: SuggestionStatuses.Waiting } row && row.Kind == change.Kind)
        {
            change = Over(Read(row.Request), change);
        }

        // The plan says whether the change can be made now, and which space it belongs to.
        var inSpace = PlanOf(change, spaceId, knowledgeAllowed).SpaceId;
        var key = KeyOf(change, inSpace);
        lock (Adding)
        {
            using var connection = database.Open();
            var held = connection.Query<(Guid Id, string Status, string Subject, string? Note, string Request, Guid? SpaceId)>(
                """
                SELECT id, status, subject, note, request, space_id AS SpaceId FROM suggestions
                WHERE status IN ('waiting', 'rejected') AND kind = @Kind ORDER BY rowid DESC
                """,
                new { change.Kind }).Select(row => (Row: row, Change: Read(row.Request))).ToList();
            if (held.Any(other => other.Row.Id != replaces && KeyOf(other.Change, other.Row.SpaceId) == key))
            {
                throw new TeamException(ErrorCodes.AlreadyExists, "That is already suggested, or was rejected.");
            }

            var place = PlaceOf(change, inSpace);
            var request = JsonSerializer.Serialize(change, SuggestedChangeJson.Default.SuggestedChange);
            if (replaces is { } old)
            {
                if (!held.Any(other => other.Row.Id == old && other.Row.Status == SuggestionStatuses.Waiting && PlaceOf(other.Change, other.Row.SpaceId) == place))
                {
                    throw Invalid(NotReplaceable);
                }

                // Approving looks at the files and the request again, so a diff seen before this no longer approves it.
                var rewritten = connection.Execute(
                    """
                    UPDATE suggestions SET subject = @Subject, request = @Request, reason = @Reason,
                      conversation_id = (SELECT id FROM conversations WHERE id = @ConversationId),
                      agent_id = (SELECT agent_id FROM conversations WHERE id = @ConversationId)
                    WHERE id = @old AND status = 'waiting'
                    """,
                    new { old, Subject = subject, Request = request, Reason = reason, origin.ConversationId });
                return rewritten == 1 ? Find(old)! : throw Decided(old);
            }

            if (!beside)
            {
                var alike = held.Where(other => PlaceOf(other.Change, other.Row.SpaceId) == place).ToList();
                var rejected = 0;
                alike.RemoveAll(other => other.Row.Status == SuggestionStatuses.Rejected && ++rejected > MostRejectedShown);
                if (alike.Count > 0)
                {
                    throw new AlikeSuggestionsException([.. alike.Select(other => new AlikeSuggestion(
                        other.Row.Id, other.Row.Status, other.Row.Subject, other.Change.Text ?? other.Change.Description ?? other.Change.Match, other.Row.Note))]);
                }
            }

            if (connection.ExecuteScalar<int>("SELECT COUNT(*) FROM suggestions WHERE status = 'waiting'") >= MostWaiting)
            {
                throw Invalid($"{MostWaiting} suggestions are already waiting. Answer some of them first.");
            }

            var id = Guid.CreateVersion7();
            connection.Execute(
                """
                INSERT INTO suggestions (id, kind, space_id, subject, request, reason, conversation_id, agent_id, status, created_at)
                VALUES (
                  @Id, @Kind, @SpaceId, @Subject, @Request, @Reason,
                  (SELECT id FROM conversations WHERE id = @ConversationId),
                  (SELECT agent_id FROM conversations WHERE id = @ConversationId),
                  'waiting', @Now)
                """,
                new
                {
                    Id = id,
                    change.Kind,
                    SpaceId = inSpace,
                    Subject = subject,
                    Request = request,
                    Reason = reason,
                    origin.ConversationId,
                    Now = time.GetUtcNow(),
                });
            return Find(id)!;
        }
    }

    /// <summary>
    /// The suggestions, the waiting ones oldest first and the others newest first: in the order they were made, which their
    /// dates do not keep when the clock is set back.
    /// </summary>
    /// <param name="status">One of <see cref="SuggestionStatuses"/>.</param>
    public IReadOnlyList<SuggestionInfo> List(string status, Guid? spaceId)
    {
        using var connection = database.Open();
        var rows = connection.Query<Row>(
            $"""
            SELECT {Columns} FROM {From}
            WHERE s.status = @status AND (@spaceId IS NULL OR s.space_id = @spaceId)
            ORDER BY s.rowid {(status == SuggestionStatuses.Waiting ? "ASC" : "DESC")}
            """,
            new { status, spaceId });
        return [.. rows.Select(Info)];
    }

    public SuggestionInfo? Find(Guid id) => Load(id) is { } row ? Info(row) : null;

    /// <summary>Puts other text or another description in a waiting suggestion, which may then be approved.</summary>
    public SuggestionInfo Edit(Guid id, string? text, string? description)
    {
        text = Trimmed(text);
        description = Trimmed(description);
        if (text is null && description is null)
        {
            throw Invalid("Say what to change: text or description.");
        }

        lock (Adding)
        {
            var row = Waiting(id);
            var request = Read(row.Request);
            request = request with { Text = text ?? request.Text, Description = description ?? request.Description };
            if (request.Kind is ChangeKinds.Agent or ChangeKinds.Skill or ChangeKinds.Space && request.Text?.Length > ManageTool.LongestInstructions)
            {
                throw Invalid($"text can be at most {ManageTool.LongestInstructions} characters.");
            }

            using var connection = database.Open();
            connection.Execute(
                "UPDATE suggestions SET request = @Request WHERE id = @id AND status = 'waiting'",
                new { id, Request = JsonSerializer.Serialize(request, SuggestedChangeJson.Default.SuggestedChange) });
            return Find(id)!;
        }
    }

    /// <summary>Makes the change, if it is still what the user was shown.</summary>
    /// <param name="shown"><see cref="SuggestionInfo.Shown"/> of the diff the user saw.</param>
    /// <returns>What was done.</returns>
    public string Approve(Guid id, string shown)
    {
        var origin = new ChangeOrigin(Waiting(id).ConversationId);
        try
        {
            return changes.Make(
                () =>
                {
                    // Looked at again in the log's lock, so that two answers at once change the files once.
                    var row = Waiting(id);
                    var plan = PlanOf(Read(row.Request), row.SpaceId).Plan;
                    return Hash(plan.Summary) == shown
                        ? plan.Change
                        : throw new TeamException(ErrorCodes.SuggestionChanged, $"It has changed since you saw it. It now reads:\n{plan.Summary}");
                },
                origin,
                (connection, transaction, changeId) =>
                {
                    // The log's lock and the check above make sure that only a waiting suggestion gets here, and the row and
                    // the files change together or not at all.
                    connection.Execute(
                        "UPDATE suggestions SET status = 'applied', change_id = @changeId, decided_at = @Now WHERE id = @id",
                        new { id, changeId, Now = time.GetUtcNow() },
                        transaction);
                });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw Invalid($"The files could not be changed: {exception.Message}");
        }
    }

    /// <summary>Turns a suggestion down, so that the same one is not made again.</summary>
    public void Reject(Guid id, string? note)
    {
        note = Trimmed(note);
        if (note?.Length > LongestNote)
        {
            throw Invalid($"note can be at most {LongestNote} characters.");
        }

        using var connection = database.Open();
        var answered = connection.Execute(
            "UPDATE suggestions SET status = 'rejected', note = @note, decided_at = @Now WHERE id = @id AND status = 'waiting'",
            new { id, note, Now = time.GetUtcNow() });
        if (answered == 0)
        {
            _ = Load(id) ?? throw NotFound(id);
            throw Decided(id);
        }
    }

    // ##### Working out a change #####

    // What the request would do as the files are now, and the space it belongs to.
    private (HomePlan Plan, Guid? SpaceId) PlanOf(SuggestedChange change, Guid? spaceId, IReadOnlyList<string>? knowledgeAllowed = null)
    {
        var space = spaceId is null ? null : SpaceLibrary.Find(paths, spaceId)?.Name ?? throw Invalid("The space is gone.");
        try
        {
            return change.Kind switch
            {
                ChangeKinds.Memory => PlanMemory(change, space),
                ChangeKinds.Knowledge => PlanKnowledge(change, space, knowledgeAllowed),
                ChangeKinds.Skill => PlanSkill(change, space),
                ChangeKinds.Agent => PlanAgent(change),
                ChangeKinds.Space => PlanSpace(change, space),
                _ => throw Invalid($"kind must be one of {string.Join(", ", ChangeKinds.All)}."),
            };
        }
        catch (ToolException refused)
        {
            throw Invalid(refused.Message);
        }
        catch (KnowledgeException refused)
        {
            throw new TeamException(refused.Code, refused.Message);
        }
    }

    private (HomePlan, Guid?) PlanMemory(SuggestedChange change, string? space)
    {
        if (change.Action is not ("add" or "replace" or "remove"))
        {
            throw Invalid("A memory suggestion adds, replaces or removes a line.");
        }

        var agent = change.Target == "agent" ? AgentOf(change.AgentId) : null;
        var inSpace = agent is { } found ? found.Space : change.Target == "space" ? space : null;
        var arguments = Arguments(("target", change.Target), ("action", change.Action), ("text", change.Text), ("match", change.Match));
        var context = new ToolContext(null, Agent: agent?.Name, AgentSpace: agent?.Space, Space: space);
        return (MemoryTool.Planned(arguments, context, paths, changes), changes.SpaceIdOf(inSpace));
    }

    private (HomePlan, Guid?) PlanKnowledge(SuggestedChange change, string? space, IReadOnlyList<string>? allowed)
    {
        var path = change.Target ?? throw Invalid("A document needs its path.");
        return (change.Action switch
        {
            "add" => knowledge.Add(space, path, change.Description ?? throw Invalid("A new document needs a description."), change.Text ?? throw Invalid("A new document needs its text."), allowed),
            "update" => knowledge.Update(space, path, change.Description, change.Text, allowed),
            _ => throw Invalid("A document suggestion adds or updates a document."),
        }, changes.SpaceIdOf(space));
    }

    private (HomePlan, Guid?) PlanSkill(SuggestedChange change, string? space)
    {
        var name = change.Target ?? throw Invalid("A skill needs its name.");
        var qualified = space is null ? name : $"{space}:{name}";
        var wanted = new DefinitionChange(Description: change.Description, Instructions: change.Text);
        return (change.Action switch
        {
            "create" => team.Create(TeamKind.Skill, qualified, wanted),
            "edit" => team.Edit(TeamKind.Skill, qualified, wanted),
            _ => throw Invalid("A skill suggestion creates or edits a skill."),
        }, changes.SpaceIdOf(space));
    }

    private (HomePlan, Guid?) PlanAgent(SuggestedChange change)
    {
        if (change.Action != "edit")
        {
            throw Invalid("An agent suggestion edits its description or instructions.");
        }

        var agent = AgentOf(change.AgentId);
        var qualified = agent.Space is null ? agent.Name : $"{agent.Space}:{agent.Name}";
        return (team.Edit(TeamKind.Agent, qualified, new DefinitionChange(Description: change.Description, Instructions: change.Text)), changes.SpaceIdOf(agent.Space));
    }

    private (HomePlan, Guid?) PlanSpace(SuggestedChange change, string? space)
    {
        if (change.Action != "edit")
        {
            throw Invalid("A space suggestion edits its description or instructions.");
        }

        var name = change.Target ?? space ?? throw Invalid("A space needs its name.");
        return (team.Edit(TeamKind.Space, name, new DefinitionChange(Description: change.Description, Instructions: change.Text)), changes.SpaceIdOf(name));
    }

    // The agent by the id kept in its file; none given means the lead agent.
    private AgentDefinition AgentOf(Guid? id) =>
        AgentLibrary.ScanAll(paths).Agents.FirstOrDefault(agent => id is null ? agent is { Name: AgentDefinition.OrchestratorName, Space: null } : agent.Id == id)
            ?? throw Invalid("The agent is gone.");

    private static JsonElement Arguments(params (string Name, string? Value)[] values) =>
        JsonSerializer.SerializeToElement(values.Where(value => value.Value is not null).ToDictionary(value => value.Name, value => value.Value));

    // ##### Reading rows #####

    private SuggestionInfo Info(Row row)
    {
        var request = Read(row.Request);
        var info = new SuggestionInfo(
            row.Id, row.Kind, request.Action, request.Target, row.Subject, row.Reason, row.Status, row.CreatedAt,
            row.SpaceId, SpaceLibrary.Find(paths, row.SpaceId)?.Name, row.ConversationId, row.ConversationTitle,
            request.Text, request.Match, request.Description, Note: row.Note, ChangeId: row.ChangeId, DecidedAt: row.DecidedAt);
        if (row.Status != SuggestionStatuses.Waiting)
        {
            return info;
        }

        try
        {
            var plan = PlanOf(request, row.SpaceId).Plan;
            return info with { Diff = plan.Summary, Shown = Hash(plan.Summary) };
        }
        catch (Exception exception) when (exception is TeamException or IOException or UnauthorizedAccessException)
        {
            return info with { Problem = exception.Message };
        }
    }

    private Row? Load(Guid id)
    {
        using var connection = database.Open();
        return connection.QuerySingleOrDefault<Row>($"SELECT {Columns} FROM {From} WHERE s.id = @id", new { id });
    }

    private Row Waiting(Guid id) =>
        Load(id) is { } row
            ? row.Status == SuggestionStatuses.Waiting ? row : throw Decided(id)
            : throw NotFound(id);

    private static SuggestedChange Read(string json) => JsonSerializer.Deserialize(json, SuggestedChangeJson.Default.SuggestedChange)!;

    // What rewrites a waiting one. Nothing of that one is written yet, so there is no line, document or skill to replace,
    // update or edit where it would only add it: the rewrite still adds it. What the rewrite leaves unsaid stays.
    private static SuggestedChange Over(SuggestedChange waiting, SuggestedChange change)
    {
        if (waiting.Action is "add" or "create" && change.Action is "replace" or "update" or "edit")
        {
            change = change with { Action = waiting.Action, Match = null };
        }

        return change.Action == waiting.Action
            ? change with { Text = change.Text ?? waiting.Text, Match = change.Match ?? waiting.Match, Description = change.Description ?? waiting.Description }
            : change;
    }

    // The same suggestion in other words of case and spacing is the same suggestion.
    private static string KeyOf(SuggestedChange change, Guid? space) =>
        string.Join('\u001f', PlaceOf(change, space), change.Action, Plain(change.Text), Plain(change.Match));

    // What a change would write to: one kind of thing, by name, agent and space.
    private static string PlaceOf(SuggestedChange change, Guid? space) =>
        string.Join('\u001f', change.Kind, Plain(change.Target), change.AgentId, space);

    private static string Plain(string? text) => string.Join(' ', (text ?? "").ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Hash(string diff) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(diff)));

    private static string? Trimmed(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static TeamException Invalid(string message) => new(ErrorCodes.InvalidRequest, message);

    private static TeamException NotFound(Guid id) => new(ErrorCodes.NotFound, $"There is no suggestion {id}.");

    private static TeamException Decided(Guid id) => new(ErrorCodes.SuggestionDecided, $"The suggestion {id} was answered already.");

    private sealed class Row
    {
        public Guid Id { get; set; }

        public string Kind { get; set; } = "";

        public Guid? SpaceId { get; set; }

        public string Subject { get; set; } = "";

        public string Request { get; set; } = "";

        public string Reason { get; set; } = "";

        public Guid? ConversationId { get; set; }

        public string? ConversationTitle { get; set; }

        public string Status { get; set; } = "";

        public string? Note { get; set; }

        public Guid? ChangeId { get; set; }

        public DateTimeOffset CreatedAt { get; set; }

        public DateTimeOffset? DecidedAt { get; set; }
    }
}
