using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Changes;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;
using Enkidu.Core.Storage;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

/// <summary>A migrated database in a temporary home, with the event log and store over it.</summary>
internal sealed class TemporaryStore : IDisposable
{
    private readonly TemporaryHome _home = new();
    private ApprovalBroker? _approvals;

    public TemporaryStore()
    {
        HomeBootstrap.Run(_home.Paths);
        Database = new Database(_home.Paths.DatabaseFile);
        Database.Migrate();
        Events = new EventLog(Database, TimeProvider.System);
        Images = new ImageFiles(_home.Paths.AttachmentsDirectory);
        Conversations = new ConversationStore(Database, Events, TimeProvider.System, Images);
        Library = new ConversationLibrary(Database, _home.Paths.ToolOutputDirectory, TimeProvider.System, Images);
        Changes = new ChangeLog(_home.Paths, Database, TimeProvider.System);
    }

    public Database Database { get; }

    public EventLog Events { get; }

    public ConversationStore Conversations { get; }

    public ConversationLibrary Library { get; }

    public ChangeLog Changes { get; }

    public ImageFiles Images { get; }

    public EnkiduPaths Paths => _home.Paths;

    public string AttachmentsDirectory => _home.Paths.AttachmentsDirectory;

    /// <summary>Gives each turn's agent and space; null leaves every loop with the lead agent and every tool.</summary>
    public Func<QueuedTurn, TurnScope>? ScopeFor { get; set; }

    /// <summary>Says whether a turn has anyone to hand work to; null never offers the tool.</summary>
    public Func<TurnScope, bool>? CanHandOver { get; set; }

    /// <summary>Makes the user's own tools for a turn; null offers none.</summary>
    public Func<TurnScope, IReadOnlyList<Tool>>? CustomTools { get; set; }

    /// <summary>Whether the loop sends images to a model, by id; null sends them to every model.</summary>
    public Func<string, CancellationToken, Task<bool>>? AcceptsImages { get; set; }

    public string ToolOutputDirectory => _home.Paths.ToolOutputDirectory;

    /// <summary>What the policy says; every tool is allowed unless a test changes it.</summary>
    public Func<string, ToolRule> Rule { get; set; } = _ => ToolRule.Allow;

    /// <summary>How long a question may wait, given the chat a person started; null waits as long as it takes.</summary>
    public Func<Guid, TimeSpan?> ApprovalLimit { get; set; } = _ => null;

    /// <summary>Told that a question starts waiting, given the chat a person started; what it gives is disposed when the question is settled.</summary>
    public Func<Guid, IDisposable?> Waiting { get; set; } = _ => null;

    /// <summary>Says why a chat may not be answered any more; null lets every chat be.</summary>
    public Func<Guid, string, string?>? SpendStop { get; set; }

    /// <summary>Judges a call in place of <see cref="Rule"/>, for a test of the policy files; null leaves it to <see cref="Rule"/>.</summary>
    public Func<string, TurnScope, bool, Ruling>? Judge { get; set; }

    /// <summary>Says whether a chat is that of a task run; null says none is.</summary>
    public Func<Guid, bool>? InRun { get; set; }

    public ApprovalBroker Approvals => _approvals ??= new ApprovalBroker(
        Conversations,
        (tool, scope, ownFiles, allowed) => Judge?.Invoke(tool, scope, ownFiles) ?? new Ruling(allowed ? ToolRule.Allow : Rule(tool), "policies/default.yaml"),
        TimeProvider.System, root => ApprovalLimit(root), root => Waiting(root));

    /// <summary>A loop over this store whose system prompt names the working folder.</summary>
    public AgentLoop Agent(IChatModel model, params Tool[] tools) => Agent(model, null, tools);

    /// <summary>The same, with summaries of earlier turns made when the prompt nears the model's window.</summary>
    public AgentLoop Agent(IChatModel model, ContextCompactor? compactor, params Tool[] tools) => new(
        Conversations,
        model,
        new ToolRegistry(tools, new Secrets(_home.Paths, _ => null), _home.Paths.ToolOutputDirectory),
        Approvals,
        (folder, _, _) => $"Working in {folder}.",
        compactor,
        AcceptsImages,
        ScopeFor,
        new UsageLog(Database, TimeProvider.System),
        CanHandOver,
        CustomTools,
        spendStop: (conversationId, modelId) => SpendStop?.Invoke(conversationId, modelId),
        inRun: conversationId => InRun?.Invoke(conversationId) == true);

    public IReadOnlyList<ConversationEvent> EventsOf(Guid conversationId, string type) =>
        [.. Events.Read(conversationId, 0).Where(entry => entry.Type == type)];

    public static T Data<T>(ConversationEvent entry) => entry.Data.Deserialize<T>(JsonSerializerOptions.Web)!;

    /// <summary>The conversation's events up to the first that matches, waiting for it to happen.</summary>
    public async Task<List<ConversationEvent>> UntilAsync(Guid conversationId, Func<ConversationEvent, bool> match)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        // Long enough for a loaded CI machine; a wait that never ends still fails, only later.
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        var seen = new List<ConversationEvent>();
        await foreach (var entry in Events.FollowAsync(conversationId, after: 0, deadline.Token))
        {
            seen.Add(entry);
            if (match(entry))
            {
                return seen;
            }
        }

        throw new InvalidOperationException("The event log closed before the expected event.");
    }

    /// <summary>The conversation's events up to the end of the given turn.</summary>
    public Task<List<ConversationEvent>> UntilEndOfAsync(Guid conversationId, Guid turnId) => UntilAsync(
        conversationId,
        entry => entry.Type == EventTypes.TurnCompleted && Data<TurnCompletedData>(entry).TurnId == turnId);

    public void Dispose()
    {
        Database.Dispose();
        _home.Dispose();
    }
}
