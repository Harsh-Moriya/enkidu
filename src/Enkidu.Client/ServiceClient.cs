using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Enkidu.Contracts;

namespace Enkidu.Client;

/// <summary>Speaks to a service through its API.</summary>
internal sealed class ServiceClient : IDisposable
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3);

    // This machine accepts a connection at once or not at all, but Windows takes two seconds to report a refusal.
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(500);

    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(250);

    // A stream that breaks as soon as it opens, again and again, stays open for far less than this.
    private static readonly TimeSpan SteadyAfter = TimeSpan.FromSeconds(2);

    private readonly HttpClient _http;
    private readonly TimeSpan _reconnectFor;
    private readonly int? _processId;
    private readonly IDisposable? _carrier;

    /// <param name="endpoint">The service to speak to.</param>
    /// <param name="reconnectFor">How long to keep trying to reopen a lost event stream.</param>
    /// <param name="carrier">What carries the connection, such as a tunnel, which lives as long as this client does.</param>
    public ServiceClient(ServiceEndpoint endpoint, TimeSpan? reconnectFor = null, IDisposable? carrier = null)
    {
        _carrier = carrier;
        // No proxy: the service is on this machine, and the token must not travel anywhere else.
        _http = new HttpClient(new SocketsHttpHandler { UseProxy = false, ConnectTimeout = ConnectTimeout })
        {
            BaseAddress = endpoint.Address,
        };
        if (endpoint.Token is not null)
        {
            _http.DefaultRequestHeaders.Authorization = new("Bearer", endpoint.Token);
        }

        _reconnectFor = reconnectFor ?? TimeSpan.FromSeconds(10);
        _processId = endpoint.ProcessId;
    }

    private static ContractsJsonContext Json => ContractsJsonContext.Default;

    /// <summary>
    /// The time zone to show times in: the one the service is set to, as its status last said, or else this computer's.
    /// </summary>
    public TimeZoneInfo Zone { get; private set; } = TimeZoneInfo.Local;

    /// <summary>The service's status, or null when nothing answers.</summary>
    /// <exception cref="ServiceException">Something answers, but not as this client's service.</exception>
    public async Task<ServiceStatus?> FindStatusAsync(CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(ProbeTimeout);
        try
        {
            using var response = await _http.GetAsync(ApiV1.Status, deadline.Token);
            Require(response);
            var status = await response.Content.ReadFromJsonAsync(Json.ServiceStatus, deadline.Token);
            Keep(status?.TimeZone);
            return status;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (JsonException)
        {
            throw new ServiceException($"Whatever is listening at {_http.BaseAddress} is not an enkidu service.");
        }
    }

    /// <param name="workingDirectory">The folder the chat's tools work in; null takes the space's.</param>
    /// <param name="agentId">The agent the chat is had with, for its whole life; null for the space's lead, or the lead agent.</param>
    /// <param name="spaceId">The space the chat is in, for its whole life; null for none.</param>
    /// <exception cref="ServiceException">The service would not start such a chat.</exception>
    public async Task<Conversation> CreateConversationAsync(
        string? workingDirectory, CancellationToken cancellationToken, Guid? agentId = null, Guid? spaceId = null)
    {
        using var response = await _http.PostAsJsonAsync(
            ApiV1.Conversations,
            new CreateConversationRequest(spaceId, workingDirectory, agentId),
            Json.CreateConversationRequest,
            cancellationToken);
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            throw new ServiceException(await ProblemOfAsync(response, cancellationToken));
        }

        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.Conversation, cancellationToken))!;
    }

    /// <param name="archived">One of <see cref="ArchiveFilters"/>.</param>
    /// <param name="query">Words to look for; null lists the chats without searching.</param>
    /// <exception cref="ServiceException">The query holds no word, or the service refused the request.</exception>
    public Task<IReadOnlyList<ConversationSummary>> ListConversationsAsync(
        string archived, string? query, int limit, CancellationToken cancellationToken) => ConversationsAsync(
        $"{ApiV1.Conversations}?archived={archived}&limit={limit}" + (query is null ? "" : $"&query={Uri.EscapeDataString(query)}"),
        query,
        cancellationToken);

    /// <summary>Every chat that can be named, the archived ones and those of sub-agents among them.</summary>
    public Task<IReadOnlyList<ConversationSummary>> ListAllConversationsAsync(int limit, CancellationToken cancellationToken) =>
        ConversationsAsync(
            $"{ApiV1.Conversations}?archived={ArchiveFilters.All}&subagents=true&limit={limit}", query: null, cancellationToken);

    private async Task<IReadOnlyList<ConversationSummary>> ConversationsAsync(
        string address, string? query, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(address, cancellationToken);
        if (response.StatusCode == HttpStatusCode.BadRequest && query is not null)
        {
            throw new ServiceException("A search needs at least one word to look for.");
        }

        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.ConversationList, cancellationToken))!.Items;
    }

    /// <param name="query">Words to look for in the id and name; null lists the models without searching.</param>
    /// <exception cref="ServiceException">The service could not have the list from the provider.</exception>
    public async Task<ModelList> ListModelsAsync(string? query, int limit, CancellationToken cancellationToken)
    {
        var address = $"{ApiV1.Models}?limit={limit}" + (query is null ? "" : $"&query={Uri.EscapeDataString(query)}");
        using var response = await _http.GetAsync(address, cancellationToken);
        if (response.StatusCode == HttpStatusCode.BadGateway)
        {
            throw new ServiceException("The list of models could not be fetched from the provider. Try again in a moment.");
        }

        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.ModelList, cancellationToken))!;
    }

    public async Task<SpaceList> ListSpacesAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(ApiV1.Spaces, cancellationToken);
        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.SpaceList, cancellationToken))!;
    }

    /// <param name="spaceId">Lists the agents as they are inside this space; null lists every agent.</param>
    public async Task<AgentList> ListAgentsAsync(CancellationToken cancellationToken, Guid? spaceId = null)
    {
        using var response = await _http.GetAsync(In(ApiV1.Agents, spaceId), cancellationToken);
        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.AgentList, cancellationToken))!;
    }

    /// <param name="spaceId">Lists the tasks as they are inside this space; null lists every task.</param>
    public async Task<TaskList> ListTasksAsync(CancellationToken cancellationToken, Guid? spaceId = null)
    {
        using var response = await _http.GetAsync(In(ApiV1.Tasks, spaceId), cancellationToken);
        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.TaskList, cancellationToken))!;
    }

    /// <summary>Releases, holds or runs a task, or releases them all: a POST to the address, and what was done.</summary>
    /// <exception cref="ServiceException">It cannot be done, and why.</exception>
    public async Task<TaskActionResult> ActOnTasksAsync(string address, CancellationToken cancellationToken)
    {
        using var response = await _http.PostAsync(address, content: null, cancellationToken);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound)
        {
            throw new ServiceException(await ProblemOfAsync(response, cancellationToken));
        }

        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.TaskActionResult, cancellationToken))!;
    }

    /// <summary>Sets the time zone the service keeps, or with null goes back to the zone of the computer it is on.</summary>
    /// <exception cref="ServiceException">There is no such zone, or it cannot be saved.</exception>
    public async Task<TimeZoneSetting> SetTimeZoneAsync(string? zone, CancellationToken cancellationToken)
    {
        using var response = await _http.PutAsJsonAsync(ApiV1.TimeZone, new SetTimeZoneRequest(zone), Json.SetTimeZoneRequest, cancellationToken);
        if (response.StatusCode is HttpStatusCode.BadRequest)
        {
            throw new ServiceException(await ProblemOfAsync(response, cancellationToken));
        }

        Require(response);
        var setting = (await response.Content.ReadFromJsonAsync(Json.TimeZoneSetting, cancellationToken))!;
        Keep(setting);
        return setting;
    }

    // A zone this computer does not know is shown in its own, rather than not at all.
    private void Keep(TimeZoneSetting? setting) =>
        Zone = setting is { Set: true } && TimeZoneInfo.TryFindSystemTimeZoneById(setting.Id, out var zone) ? zone : TimeZoneInfo.Local;

    /// <summary>Where the web app is served and the devices that sign in to it.</summary>
    public async Task<WebState> GetWebAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(ApiV1.Web, cancellationToken);
        return await WebStateOfAsync(response, cancellationToken);
    }

    /// <summary>Saves where the web app is served, which applies when the service next starts.</summary>
    /// <exception cref="ServiceException">The domain or port cannot be used.</exception>
    public async Task<WebState> SetWebAsync(string domain, int? port, CancellationToken cancellationToken)
    {
        using var response = await _http.PutAsJsonAsync(ApiV1.Web, new SetWebRequest(domain, port), Json.SetWebRequest, cancellationToken);
        return await WebStateOfAsync(response, cancellationToken);
    }

    public async Task<WebState> TurnWebOffAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.DeleteAsync(ApiV1.Web, cancellationToken);
        return await WebStateOfAsync(response, cancellationToken);
    }

    /// <summary>Makes the code a new device adds its passkey with.</summary>
    /// <exception cref="ServiceException">The web app is off.</exception>
    public async Task<WebPairingCode> MakeWebPairingCodeAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.PostAsync(ApiV1.WebPairing, content: null, cancellationToken);
        if (response.StatusCode is HttpStatusCode.Conflict)
        {
            throw new ServiceException(await ProblemOfAsync(response, cancellationToken));
        }

        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.WebPairingCode, cancellationToken))!;
    }

    /// <exception cref="ServiceException">There is no device with that name.</exception>
    public async Task RemoveWebDeviceAsync(string name, CancellationToken cancellationToken)
    {
        using var response = await _http.DeleteAsync($"{ApiV1.WebDevices}?name={Uri.EscapeDataString(name)}", cancellationToken);
        if (response.StatusCode is HttpStatusCode.NotFound)
        {
            throw new ServiceException(await ProblemOfAsync(response, cancellationToken));
        }

        Require(response);
    }

    private async Task<WebState> WebStateOfAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict)
        {
            throw new ServiceException(await ProblemOfAsync(response, cancellationToken));
        }

        if (response.StatusCode is HttpStatusCode.NotFound)
        {
            throw new ServiceException("The running service is older than this command. Restart it with: enkidu stop");
        }

        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.WebState, cancellationToken))!;
    }

    /// <summary>The questions about calls that are waiting for an answer, in every chat.</summary>
    public async Task<PendingApprovalList> ListPendingApprovalsAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync($"{ApiV1.Approvals}?pending", cancellationToken);
        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.PendingApprovalList, cancellationToken))!;
    }

    /// <summary>The runs of every task that ended after a time, oldest first.</summary>
    public async Task<TaskRunReportList> ListRunsEndedAfterAsync(DateTimeOffset after, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(
            $"{ApiV1.Runs}?endedAfter={Uri.EscapeDataString(after.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture))}",
            cancellationToken);
        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.TaskRunReportList, cancellationToken))!;
    }

    /// <summary>
    /// Yields what happens anywhere in the service, from a first <see cref="NoticeTypes.Ready"/> notice, until the stream drops.
    /// Nothing is reopened: whoever follows lists what it missed and follows again.
    /// </summary>
    /// <exception cref="ServiceException">The stream could not be opened, or it broke.</exception>
    public async IAsyncEnumerable<Notice> FollowNoticesAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        HttpResponseMessage response;
        try
        {
            response = await _http.GetAsync(ApiV1.Notices, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (HttpRequestException problem)
        {
            throw new ServiceException($"Could not reach the service: {problem.Message}");
        }

        using (response)
        {
            Require(response);
            await using var frames = SseParser
                .Create(await response.Content.ReadAsStreamAsync(cancellationToken), (_, data) => JsonSerializer.Deserialize(data, Json.Notice)!)
                .EnumerateAsync(cancellationToken)
                .GetAsyncEnumerator(cancellationToken);
            while (true)
            {
                try
                {
                    if (!await frames.MoveNextAsync())
                    {
                        yield break;
                    }
                }
                catch (Exception exception) when (exception is HttpRequestException or IOException)
                {
                    throw new ServiceException("The stream of notices broke.");
                }

                yield return frames.Current.Data;
            }
        }
    }

    /// <summary>A task's runs, newest first.</summary>
    /// <exception cref="ServiceException">There is no such task.</exception>
    public async Task<TaskRunList> ListTaskRunsAsync(string name, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(ApiV1.TaskRuns(name), cancellationToken);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound)
        {
            throw new ServiceException(await ProblemOfAsync(response, cancellationToken));
        }

        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.TaskRunList, cancellationToken))!;
    }

    /// <param name="by">One of <see cref="UsageDimensions"/>.</param>
    /// <param name="from">The first day of the range; the service takes the last thirty days when null.</param>
    public async Task<UsageReport> GetUsageAsync(string by, DateOnly? from, CancellationToken cancellationToken)
    {
        var address = $"{ApiV1.Usage}?by={by}" + (from is null ? "" : $"&from={from.Value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}");
        using var response = await _http.GetAsync(address, cancellationToken);
        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.UsageReport, cancellationToken))!;
    }

    /// <param name="spaceId">Lists the skills of this space too; null lists those that work everywhere.</param>
    public async Task<SkillList> ListSkillsAsync(CancellationToken cancellationToken, Guid? spaceId = null)
    {
        using var response = await _http.GetAsync(In(ApiV1.Skills, spaceId), cancellationToken);
        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.SkillList, cancellationToken))!;
    }

    /// <param name="spaceId">Lists the knowledge of this space too; null lists that which works everywhere.</param>
    public async Task<KnowledgeList> ListKnowledgeAsync(CancellationToken cancellationToken, Guid? spaceId = null)
    {
        using var response = await _http.GetAsync(In(ApiV1.Knowledge, spaceId), cancellationToken);
        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.KnowledgeList, cancellationToken))!;
    }

    /// <exception cref="ServiceException">There is no such document.</exception>
    public async Task<KnowledgeText> GetKnowledgeAsync(string path, CancellationToken cancellationToken, Guid? spaceId = null)
    {
        using var response = await _http.GetAsync(In(ApiV1.KnowledgeDocument(path), spaceId), cancellationToken);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound)
        {
            throw new ServiceException(await ProblemOfAsync(response, cancellationToken));
        }

        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.KnowledgeText, cancellationToken))!;
    }

    /// <summary>Writes, changes, moves or retires a knowledge document, and returns what the service says was done.</summary>
    /// <param name="spaceId">The space whose knowledge it is; null for the knowledge that works everywhere.</param>
    /// <exception cref="ServiceException">The change cannot be made, and why.</exception>
    public Task<string> ChangeKnowledgeAsync(
        HttpMethod method, string path, KnowledgeChange? change, CancellationToken cancellationToken, Guid? spaceId = null) =>
        ChangeAsync(
            method,
            In(ApiV1.KnowledgeDocument(path), spaceId),
            change is null ? null : JsonContent.Create(change, Json.KnowledgeChange),
            cancellationToken);

    /// <summary>Makes the held weekly task that tidies the knowledge, and returns what the service says was done.</summary>
    /// <param name="spaceId">The space whose knowledge it tidies; null for the knowledge that works everywhere.</param>
    /// <exception cref="ServiceException">The task cannot be made, as when it is already there.</exception>
    public Task<string> CreateLibrarianAsync(CancellationToken cancellationToken, Guid? spaceId = null) =>
        ChangeAsync(HttpMethod.Post, In(ApiV1.KnowledgeLibrarian, spaceId), content: null, cancellationToken);

    /// <summary>Makes the held weekly task that looks back over the chats and suggests from them, and returns what the service says was done.</summary>
    /// <param name="spaceId">The space whose chats it reads; null for the chats that are in no space.</param>
    /// <exception cref="ServiceException">The task cannot be made, as when it is already there.</exception>
    public Task<string> CreateLearningReviewAsync(CancellationToken cancellationToken, Guid? spaceId = null) =>
        ChangeAsync(HttpMethod.Post, In(ApiV1.LearningReview, spaceId), content: null, cancellationToken);

    /// <summary>The changes made to memory, knowledge, skills, agents and spaces, newest first.</summary>
    /// <param name="kind">One of <see cref="ChangeKinds"/>; null for every kind.</param>
    /// <param name="spaceId">Only the changes to this space; null for all.</param>
    /// <exception cref="ServiceException">The kind or the limit is not allowed.</exception>
    public async Task<ChangeList> ListChangesAsync(CancellationToken cancellationToken, string? kind = null, Guid? spaceId = null, int? limit = null)
    {
        List<string> query = [];
        if (kind is not null)
        {
            query.Add($"kind={Uri.EscapeDataString(kind)}");
        }

        if (spaceId is { } space)
        {
            query.Add($"spaceId={space}");
        }

        if (limit is { } most)
        {
            query.Add($"limit={most}");
        }

        using var response = await _http.GetAsync(query.Count == 0 ? ApiV1.Changes : $"{ApiV1.Changes}?{string.Join('&', query)}", cancellationToken);
        if (response.StatusCode is HttpStatusCode.BadRequest)
        {
            throw new ServiceException(await ProblemOfAsync(response, cancellationToken));
        }

        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.ChangeList, cancellationToken))!;
    }

    /// <summary>One change and what it did to the files.</summary>
    /// <exception cref="ServiceException">There is no such change.</exception>
    public async Task<ChangeText> GetChangeAsync(Guid id, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(ApiV1.ChangeOf(id), cancellationToken);
        if (response.StatusCode is HttpStatusCode.NotFound)
        {
            throw new ServiceException(await ProblemOfAsync(response, cancellationToken));
        }

        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.ChangeText, cancellationToken))!;
    }

    /// <summary>Takes a change back, and returns what the service says was done.</summary>
    /// <exception cref="ServiceException">There is no such change, or it cannot be taken back, and why.</exception>
    public Task<string> UndoChangeAsync(Guid id, CancellationToken cancellationToken) =>
        ChangeAsync(HttpMethod.Post, ApiV1.ChangeUndoOf(id), content: null, cancellationToken);

    /// <summary>The suggestions with one status: the waiting ones oldest first, with the diff each would make now.</summary>
    /// <param name="status">One of <see cref="SuggestionStatuses"/>.</param>
    /// <param name="spaceId">Only the suggestions of this space; null for all.</param>
    public async Task<SuggestionList> ListSuggestionsAsync(CancellationToken cancellationToken, string status = SuggestionStatuses.Waiting, Guid? spaceId = null)
    {
        var query = $"status={Uri.EscapeDataString(status)}{(spaceId is { } space ? $"&spaceId={space}" : "")}";
        using var response = await _http.GetAsync($"{ApiV1.Suggestions}?{query}", cancellationToken);
        if (response.StatusCode is HttpStatusCode.BadRequest)
        {
            throw new ServiceException(await ProblemOfAsync(response, cancellationToken));
        }

        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.SuggestionList, cancellationToken))!;
    }

    /// <summary>Puts other text or another description in a waiting suggestion.</summary>
    /// <exception cref="ServiceException">There is no such suggestion, it was answered already, or what is given is not allowed.</exception>
    public async Task<SuggestionInfo> EditSuggestionAsync(Guid id, EditSuggestionRequest edit, CancellationToken cancellationToken)
    {
        using var response = await _http.PatchAsync(ApiV1.SuggestionOf(id), JsonContent.Create(edit, Json.EditSuggestionRequest), cancellationToken);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        {
            throw new ServiceException(await ProblemOfAsync(response, cancellationToken));
        }

        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.SuggestionInfo, cancellationToken))!;
    }

    /// <summary>Applies a suggestion if its diff is still the one shown, and returns what the service says was done.</summary>
    /// <param name="shown"><see cref="SuggestionInfo.Shown"/> of the diff that was shown.</param>
    /// <exception cref="ServiceException">It cannot be applied, was answered already, or has changed since; the message says which.</exception>
    public Task<string> ApproveSuggestionAsync(Guid id, string shown, CancellationToken cancellationToken) =>
        ChangeAsync(HttpMethod.Post, ApiV1.SuggestionApproveOf(id), JsonContent.Create(new ApproveSuggestionRequest(shown), Json.ApproveSuggestionRequest), cancellationToken);

    /// <summary>Turns a suggestion down, and returns what the service says was done.</summary>
    public Task<string> RejectSuggestionAsync(Guid id, string? note, CancellationToken cancellationToken) =>
        ChangeAsync(HttpMethod.Post, ApiV1.SuggestionRejectOf(id), JsonContent.Create(new RejectSuggestionRequest(note), Json.RejectSuggestionRequest), cancellationToken);

    /// <summary>The files agents made and the ones put in the files folders, newest first.</summary>
    /// <param name="query">The filters, as a query string such as <c>?state=missing</c>; empty for none.</param>
    /// <exception cref="ServiceException">A filter is not allowed.</exception>
    public async Task<AgentFileList> ListFilesAsync(CancellationToken cancellationToken, string query = "")
    {
        using var response = await _http.GetAsync(ApiV1.Files + query, cancellationToken);
        await RequireFileAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync(Json.AgentFileList, cancellationToken))!;
    }

    /// <summary>Saves what a file holds into <paramref name="destination"/>, which is replaced.</summary>
    /// <exception cref="ServiceException">There is no such file, or it cannot be read.</exception>
    public async Task DownloadFileAsync(Guid id, string destination, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(ApiV1.FileContentOf(id), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await RequireFileAsync(response, cancellationToken);
        await using var saved = File.Create(destination);
        await response.Content.CopyToAsync(saved, cancellationToken);
    }

    /// <summary>Saves a backup of the service's home folder into <paramref name="destination"/>, which is replaced.</summary>
    /// <returns>The size of the file.</returns>
    /// <exception cref="ServiceException">The service would not make one.</exception>
    public async Task<long> DownloadBackupAsync(string destination, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(ApiV1.Backup, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        Require(response);
        await using var saved = File.Create(destination);
        try
        {
            await response.Content.CopyToAsync(saved, cancellationToken);
        }
        catch (HttpRequestException)
        {
            // The service ends the response early when it cannot read a file, and logs which; the connection says nothing more.
            throw new ServiceException("The service stopped sending the backup before it was whole, so nothing was saved. The service's log, in state/logs, says why.");
        }

        return saved.Length;
    }

    /// <summary>Renames, moves or describes a file.</summary>
    /// <exception cref="ServiceException">The change cannot be made, and why.</exception>
    public async Task<AgentFile> ChangeFileAsync(Guid id, AgentFileChange change, CancellationToken cancellationToken)
    {
        using var response = await _http.PatchAsJsonAsync(ApiV1.FileOf(id), change, Json.AgentFileChange, cancellationToken);
        await RequireFileAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync(Json.AgentFile, cancellationToken))!;
    }

    /// <summary>Moves a file into removed/.</summary>
    /// <exception cref="ServiceException">There is no such file, or it was removed already.</exception>
    public async Task<AgentFile> RemoveFileAsync(Guid id, CancellationToken cancellationToken)
    {
        using var response = await _http.DeleteAsync(ApiV1.FileOf(id), cancellationToken);
        await RequireFileAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync(Json.AgentFile, cancellationToken))!;
    }

    private async Task RequireFileAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        {
            throw new ServiceException(await ProblemOfAsync(response, cancellationToken));
        }

        Require(response);
    }

    /// <param name="spaceId">Lists what a chat in this space is given; null lists every custom tool there is.</param>
    public async Task<CustomToolList> ListToolsAsync(CancellationToken cancellationToken, Guid? spaceId = null)
    {
        using var response = await _http.GetAsync(In(ApiV1.Tools, spaceId), cancellationToken);
        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.CustomToolList, cancellationToken))!;
    }

    /// <param name="spaceId">Lists what a chat in this space is given; null lists every server there is.</param>
    public async Task<McpServerList> ListMcpServersAsync(CancellationToken cancellationToken, Guid? spaceId = null)
    {
        using var response = await _http.GetAsync(In(ApiV1.Mcp, spaceId), cancellationToken);
        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.McpServerList, cancellationToken))!;
    }

    public async Task<ExtensionList> GetExtensionsAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(ApiV1.Extensions, cancellationToken);
        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.ExtensionList, cancellationToken))!;
    }

    public async Task<ProviderList> ListProvidersAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(ApiV1.Providers, cancellationToken);
        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.ProviderList, cancellationToken))!;
    }

    /// <summary>Stores the key of a provider, or removes it when <paramref name="key"/> is null.</summary>
    /// <exception cref="ServiceException">There is no such provider, the key is not one, or it comes from the environment.</exception>
    public async Task<ProviderInfo> ChangeProviderKeyAsync(string name, string? key, CancellationToken cancellationToken)
    {
        using var response = key is null
            ? await _http.DeleteAsync(ApiV1.ProviderKey(name), cancellationToken)
            : await _http.PutAsJsonAsync(ApiV1.ProviderKey(name), new SetKeyRequest(key), Json.SetKeyRequest, cancellationToken);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        {
            throw new ServiceException(await ProblemOfAsync(response, cancellationToken));
        }

        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.ProviderInfo, cancellationToken))!;
    }

    public async Task<VaultList> ListVaultAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(ApiV1.Vault, cancellationToken);
        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.VaultList, cancellationToken))!;
    }

    /// <exception cref="ServiceException">A part of the entry will not do.</exception>
    public async Task<VaultEntryInfo> SetVaultEntryAsync(string name, SetVaultEntryRequest entry, CancellationToken cancellationToken)
    {
        using var response = await _http.PutAsJsonAsync(ApiV1.VaultEntry(name), entry, Json.SetVaultEntryRequest, cancellationToken);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound)
        {
            throw new ServiceException(await ProblemOfAsync(response, cancellationToken));
        }

        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.VaultEntryInfo, cancellationToken))!;
    }

    /// <exception cref="ServiceException">There is no entry of the name.</exception>
    public async Task RemoveVaultEntryAsync(string name, CancellationToken cancellationToken)
    {
        using var response = await _http.DeleteAsync(ApiV1.VaultEntry(name), cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new ServiceException(await ProblemOfAsync(response, cancellationToken));
        }

        Require(response);
    }

    /// <exception cref="ServiceException">The service would not take the token, or could not reach the bot with it.</exception>
    public Task<TelegramStatus> GetTelegramAsync(CancellationToken cancellationToken) =>
        TelegramAsync(HttpMethod.Get, ApiV1.Telegram, content: null, cancellationToken);

    public Task<TelegramStatus> SetTelegramTokenAsync(string token, CancellationToken cancellationToken) => TelegramAsync(
        HttpMethod.Put, ApiV1.TelegramToken, JsonContent.Create(new SetTelegramTokenRequest(token), Json.SetTelegramTokenRequest), cancellationToken);

    public Task<TelegramStatus> StartTelegramPairingAsync(CancellationToken cancellationToken) =>
        TelegramAsync(HttpMethod.Post, ApiV1.TelegramPairing, content: null, cancellationToken);

    public Task<TelegramStatus> RemoveTelegramAsync(CancellationToken cancellationToken) =>
        TelegramAsync(HttpMethod.Delete, ApiV1.Telegram, content: null, cancellationToken);

    private async Task<TelegramStatus> TelegramAsync(
        HttpMethod method, string address, HttpContent? content, CancellationToken cancellationToken)
    {
        using var response = await _http.SendAsync(new HttpRequestMessage(method, address) { Content = content }, cancellationToken);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict or HttpStatusCode.BadGateway)
        {
            throw new ServiceException(await ProblemOfAsync(response, cancellationToken));
        }

        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.TelegramStatus, cancellationToken))!;
    }

    public async Task<ConversationDetail> GetConversationAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(ApiV1.Conversation(conversationId), cancellationToken);
        RequireChat(response, conversationId);
        return (await response.Content.ReadFromJsonAsync(Json.ConversationDetail, cancellationToken))!;
    }

    public async Task<ConversationSummary> UpdateConversationAsync(
        Guid conversationId, UpdateConversationRequest change, CancellationToken cancellationToken)
    {
        using var response = await _http.PatchAsJsonAsync(
            ApiV1.Conversation(conversationId), change, Json.UpdateConversationRequest, cancellationToken);
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            throw new ServiceException(await ProblemOfAsync(response, cancellationToken));
        }

        RequireChat(response, conversationId);
        return (await response.Content.ReadFromJsonAsync(Json.ConversationSummary, cancellationToken))!;
    }

    public async Task DeleteConversationAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        using var response = await _http.DeleteAsync(ApiV1.Conversation(conversationId), cancellationToken);
        RequireChat(response, conversationId);
    }

    /// <exception cref="ServiceException">A reply is being written, or the summary could not be made.</exception>
    public async Task<CompactResult> CompactAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        using var response = await _http.PostAsync(ApiV1.Compact(conversationId), content: null, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            throw new ServiceException("A reply is still being written. Wait for it, or cancel it, first.");
        }

        if (response.StatusCode == HttpStatusCode.BadGateway)
        {
            throw new ServiceException($"The summary could not be made. {await ProblemOfAsync(response, cancellationToken)}");
        }

        RequireChat(response, conversationId);
        return (await response.Content.ReadFromJsonAsync(Json.CompactResult, cancellationToken))!;
    }

    public async Task<string> ExportConversationAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(ApiV1.Export(conversationId), cancellationToken);
        RequireChat(response, conversationId);
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    public async Task<PostMessageResponse> PostMessageAsync(
        Guid conversationId, string content, CancellationToken cancellationToken, IReadOnlyList<ImageInput>? images = null)
    {
        using var response = await _http.PostAsJsonAsync(
            ApiV1.Messages(conversationId), new PostMessageRequest(content, images), Json.PostMessageRequest, cancellationToken);
        // The service says why it did not take the message: an image it cannot use, or a model that cannot see one.
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            throw new ServiceException(await ProblemOfAsync(response, cancellationToken));
        }

        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.PostMessageResponse, cancellationToken))!;
    }

    /// <summary>Creates, changes or removes a space or an agent, and returns what the service says was done.</summary>
    /// <exception cref="ServiceException">The change cannot be made, and why.</exception>
    public Task<string> ChangeDefinitionAsync(
        HttpMethod method, string address, DefinitionChange? change, CancellationToken cancellationToken) =>
        ChangeAsync(method, address, change is null ? null : JsonContent.Create(change, Json.DefinitionChange), cancellationToken);

    /// <summary>Creates, changes or removes a task, and returns what the service says was done.</summary>
    /// <exception cref="ServiceException">The change cannot be made, and why.</exception>
    public Task<string> ChangeTaskAsync(HttpMethod method, string address, TaskChange? change, CancellationToken cancellationToken) =>
        ChangeAsync(method, address, change is null ? null : JsonContent.Create(change, Json.TaskChange), cancellationToken);

    private async Task<string> ChangeAsync(HttpMethod method, string address, HttpContent? content, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, address) { Content = content };
        using var response = await _http.SendAsync(request, cancellationToken);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        {
            throw new ServiceException(await ProblemOfAsync(response, cancellationToken));
        }

        Require(response);
        return (await response.Content.ReadFromJsonAsync(Json.DefinitionResult, cancellationToken))!.Message;
    }

    public async Task CancelTurnAsync(Guid conversationId, Guid turnId, CancellationToken cancellationToken)
    {
        using var response = await _http.PostAsync(ApiV1.CancelTurn(conversationId, turnId), content: null, cancellationToken);
        Require(response);
    }

    /// <param name="conversationId">The conversation that asked.</param>
    /// <param name="approvalId">What was asked.</param>
    /// <param name="answer">One of <see cref="ApprovalAnswers"/>.</param>
    /// <param name="cancellationToken">Abandons the request.</param>
    /// <param name="text">The words that answer a question, with <see cref="ApprovalAnswers.Reply"/>.</param>
    /// <returns>Whether this answer was taken; false when the question had been settled already.</returns>
    public async Task<bool> AnswerApprovalAsync(
        Guid conversationId, Guid approvalId, string answer, CancellationToken cancellationToken, string? text = null)
    {
        using var response = await _http.PostAsJsonAsync(
            ApiV1.Approval(conversationId, approvalId),
            new AnswerApprovalRequest(answer, text),
            Json.AnswerApprovalRequest,
            cancellationToken);
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            return false;
        }

        Require(response);
        return true;
    }

    public async Task StopServiceAsync(CancellationToken cancellationToken)
    {
        using var response = await _http.PostAsync(ApiV1.StopService, content: null, cancellationToken);
        Require(response);
    }

    /// <summary>
    /// Yields the conversation's events numbered above <paramref name="after"/> for as long as the caller reads,
    /// reopening the stream after the last event received whenever it drops.
    /// </summary>
    /// <exception cref="ServiceException">The stream could not be reopened in time, or the service refused it.</exception>
    public async IAsyncEnumerable<ConversationEvent> FollowAsync(
        Guid conversationId,
        long after,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var last = after;
        long? lostAt = null;
        while (true)
        {
            using (var response = await TryOpenEventsAsync(conversationId, last, cancellationToken))
            {
                if (response is not null)
                {
                    var openedAt = Stopwatch.GetTimestamp();
                    await using var frames = SseParser
                        .Create(
                            await response.Content.ReadAsStreamAsync(cancellationToken),
                            (_, data) => JsonSerializer.Deserialize(data, Json.ConversationEvent)!)
                        .EnumerateAsync(cancellationToken)
                        .GetAsyncEnumerator(cancellationToken);
                    while (await TryReadAsync(frames))
                    {
                        var next = frames.Current.Data;
                        last = next.Seq;
                        lostAt = null;
                        yield return next;
                    }

                    // Opening alone proves little, but a quiet conversation may have nothing to send for a long while.
                    if (Stopwatch.GetElapsedTime(openedAt) >= SteadyAfter)
                    {
                        lostAt = null;
                    }
                }
            }

            lostAt ??= Stopwatch.GetTimestamp();
            if (Stopwatch.GetElapsedTime(lostAt.Value) >= _reconnectFor)
            {
                throw new ServiceException($"Lost the connection to the service at {_http.BaseAddress}.");
            }

            await Task.Delay(RetryDelay, cancellationToken);
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        _carrier?.Dispose();
    }

    private async Task<HttpResponseMessage?> TryOpenEventsAsync(Guid conversationId, long after, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ApiV1.Events(conversationId));
        request.Headers.Add("Last-Event-ID", after.ToString(System.Globalization.CultureInfo.InvariantCulture));
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        Require(response);
        return response;
    }

    private static async ValueTask<bool> TryReadAsync(IAsyncEnumerator<SseItem<ConversationEvent>> frames)
    {
        try
        {
            return await frames.MoveNextAsync();
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            return false;
        }
    }

    // A chat that is not there, or that is busy, is explained in the user's terms.
    private void RequireChat(HttpResponseMessage response, Guid conversationId)
    {
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            response.Dispose();
            throw new ServiceException($"There is no chat {conversationId}.");
        }

        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            response.Dispose();
            throw new ServiceException("That chat has a reply in progress. Cancel it first.");
        }

        Require(response);
    }

    private static string In(string address, Guid? spaceId) => spaceId is null ? address : $"{address}?spaceId={spaceId}";

    // The service says what was wrong with a request in the detail of its problem response.
    private static async Task<string> ProblemOfAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            using var problem = await System.Text.Json.JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            if (problem.RootElement.TryGetProperty("detail", out var detail) && detail.GetString() is { Length: > 0 } text)
            {
                return text;
            }
        }
        catch (System.Text.Json.JsonException)
        {
        }

        return "The service refused the request.";
    }

    private void Require(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var running = _processId is { } id ? $" It is running as process {id}." : "";
        var problem = response.StatusCode == HttpStatusCode.Unauthorized
            ? $"The service at {_http.BaseAddress} refused the token. It may belong to another home folder or use another token.{running}"
            : $"The service answered {(int)response.StatusCode} {response.ReasonPhrase} to {response.RequestMessage!.RequestUri!.AbsolutePath}.";
        response.Dispose();
        throw new ServiceException(problem);
    }
}
