using System.Net;
using System.Text.Json;
using System.Threading.Channels;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Conversations;
using Enkidu.Core.Tasks;
using Lib.Net.Http.WebPush;
using Lib.Net.Http.WebPush.Authentication;
using Serilog.Core;

namespace Enkidu.Service;

/// <summary>
/// Sends the web app's notifications: what needs an answer while nobody is looking, how a task's run went, and that a reply
/// is ready to a message sent from the app. What is sent is encrypted for the one device, so the push service that carries it
/// cannot read it.
/// </summary>
internal sealed class PushSender : IAsyncDisposable
{
    private const int LongestTitle = 80;
    private const int LongestBody = 400;

    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Kept = TimeSpan.FromDays(1);

    private readonly WebParts _web;
    private readonly NoticeFeed _notices;
    private readonly EventLog _events;
    private readonly WaitingApprovals _waiting;
    private readonly ConversationLibrary _library;
    private readonly TaskRuns _runs;
    private readonly TaskStore _tasks;
    private readonly TimeProvider _time;
    private readonly Logger _logger;
    private readonly PushServiceClient _client;
    private readonly VapidAuthentication _authentication;
    private readonly CancellationTokenSource _stopping = new();
    // One thing is told at a time, in the order it happened.
    private readonly Channel<Func<Task>> _work = Channel.CreateUnbounded<Func<Task>>();
    // A question or run that is both caught up on and announced is told once.
    private readonly HashSet<Guid> _told = [];
    private Task _following = Task.CompletedTask;
    private Task _sending = Task.CompletedTask;

    public PushSender(
        WebParts web,
        (string Public, string Private) keys,
        NoticeFeed notices,
        EventLog events,
        WaitingApprovals waiting,
        ConversationLibrary library,
        TaskRuns runs,
        TaskStore tasks,
        TimeProvider time,
        Logger logger,
        HttpClient http)
    {
        _web = web;
        _notices = notices;
        _events = events;
        _waiting = waiting;
        _library = library;
        _runs = runs;
        _tasks = tasks;
        _time = time;
        _logger = logger;
        // A push service that asks to be tried later is tried once more below, as any other that fails is.
        _client = new PushServiceClient(http) { AutoRetryAfter = false };
        _authentication = new VapidAuthentication(keys.Public, keys.Private) { Subject = $"https://{web.Settings!.Domain}" };
    }

    public void Start()
    {
        _events.Appended += OnAppended;
        _following = Task.Run(FollowAsync);
        _sending = Task.Run(SendWorkAsync);
    }

    public async ValueTask DisposeAsync()
    {
        _events.Appended -= OnAppended;
        await _stopping.CancelAsync();
        _work.Writer.TryComplete();
        await Task.WhenAll(_following, _sending);
        _authentication.Dispose();
        _stopping.Dispose();
    }

    private async Task FollowAsync()
    {
        try
        {
            await foreach (var notice in _notices.FollowAsync(_stopping.Token))
            {
                _work.Writer.TryWrite(() => TellAsync(notice));
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task SendWorkAsync()
    {
        await foreach (var work in _work.Reader.ReadAllAsync())
        {
            if (_stopping.IsCancellationRequested)
            {
                return;
            }

            try
            {
                await work();
            }
            catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                _logger.Warning(exception, "A notification could not be made");
            }
        }
    }

    // The log is locked here, so the work is only noted.
    private void OnAppended(ConversationEvent appended)
    {
        if (appended.Type == EventTypes.TurnCompleted && _web.FromApp.GetValueOrDefault(appended.ConversationId))
        {
            _work.Writer.TryWrite(() => ReplyAsync(appended));
        }
    }

    private async Task TellAsync(Notice notice)
    {
        switch (notice.Type)
        {
            case NoticeTypes.Ready:
                await CatchUpAsync();
                break;
            // As on Telegram: a task's question always comes, and any other when nobody is looking at its chat.
            case NoticeTypes.ApprovalRequested when notice.Question is { } question && (question.Task is not null || !question.Watched):
                await AskAsync(question);
                break;
            case NoticeTypes.ChatUnwatched:
                foreach (var waiting in _waiting.List().Where(waiting => waiting.ConversationId == notice.ConversationId))
                {
                    await AskAsync(waiting);
                }

                break;
            case NoticeTypes.RunEnded when notice.Run is { } run:
                await ReportAsync(run);
                break;
            case NoticeTypes.SignInEnded when notice.Account is { } account && _web.Store.Subscribers().Count > 0:
                var tag = $"account {account}";
                await SendAsync(
                    new PushNotice("Sign in again", Short($"The sign-in to {account} has ended. Sign in under More, Accounts.", LongestBody), null, null, tag),
                    new PushNotice("Enkidu", "A sign-in has ended.", null, null, tag),
                    Kept);
                break;
        }
    }

    // What ended or began to wait while the service was not yet listening, such as a run the last one left unfinished.
    private async Task CatchUpAsync()
    {
        foreach (var question in _waiting.List().Where(question => question.Task is not null || !question.Watched))
        {
            await AskAsync(question);
        }

        var subscribers = _web.Store.Subscribers();
        if (subscribers.Count == 0)
        {
            return;
        }

        // Nothing from before anyone asked for notifications, and nothing old.
        var since = subscribers.Min(subscriber => subscriber.AddedAt);
        var oldest = _time.GetUtcNow() - Kept;
        foreach (var report in _runs.ReportsEndedAfter(since > oldest ? since : oldest))
        {
            if (_tasks.ReportOf(report.Run.Id).ReportedAt is null)
            {
                await ReportAsync(report);
            }
        }
    }

    private async Task AskAsync(PendingApproval question)
    {
        if (_told.Contains(question.ApprovalId) || _web.Store.Subscribers().Count == 0)
        {
            return;
        }

        var asking = question.Kind == PendingKinds.Question;
        var where = question.Task ?? TitleOf(question.ConversationId) ?? "A chat";
        var tag = question.ApprovalId.ToString();
        var full = new PushNotice(
            Short($"{(asking ? "Question" : "Approve")} · {where}", LongestTitle),
            Short(question.Summary, LongestBody),
            question.ConversationId,
            asking ? null : question.ApprovalId,
            tag);
        // What is not shown is not answered from there, so there are no buttons.
        var bare = new PushNotice(
            "Enkidu", asking ? "You are asked a question." : "Something waits for your approval.", question.ConversationId, null, tag);
        var left = question.ExpiresAt is { } expires ? expires - _time.GetUtcNow() : Kept;
        await SendAsync(full, bare, left > TimeSpan.FromMinutes(1) ? left : TimeSpan.FromMinutes(1));
        _told.Add(question.ApprovalId);
    }

    private async Task ReportAsync(TaskRunReport report)
    {
        var run = report.Run;
        if (_web.Store.Subscribers().Count == 0 || !_told.Add(run.Id))
        {
            return;
        }

        var said = run.ConversationId is { } chat ? LastReply(chat, turnId: null) : null;
        var tag = run.Id.ToString();
        var full = new PushNotice(
            Short($"{report.Task} {TelegramBot.Said(run.Status)}", LongestTitle),
            Short(said ?? run.Reason ?? "", LongestBody),
            run.ConversationId,
            null,
            tag);
        var bare = new PushNotice("Enkidu", "A task finished.", run.ConversationId, null, tag);
        if (await SendAsync(full, bare, Kept) is { } problem)
        {
            _tasks.ReportFailed(run.Id, problem);
        }
        else
        {
            _tasks.ReportSent(run.Id);
        }
    }

    private async Task ReplyAsync(ConversationEvent completed)
    {
        var turn = completed.Data.Deserialize(ContractsJsonContext.Default.TurnCompletedData)!;
        var chat = completed.ConversationId;
        // Somebody looking at the chat sees the reply arrive. A turn that was stopped was stopped by the user.
        if (turn.Status is not (TurnStatuses.Completed or TurnStatuses.Failed)
            || _events.Followers(chat) > 0
            || _web.Store.Subscribers().Count == 0)
        {
            return;
        }

        var said = turn.Status == TurnStatuses.Failed ? turn.Error?.Message : LastReply(chat, turn.TurnId);
        var tag = chat.ToString();
        await SendAsync(
            new PushNotice(Short(TitleOf(chat) ?? "A chat", LongestTitle), Short(said ?? "", LongestBody), chat, null, tag),
            new PushNotice("Enkidu", "A reply is ready.", chat, null, tag),
            Kept);
    }

    private string? TitleOf(Guid conversationId) =>
        _library.Summary(conversationId) is { } summary ? (summary.Title ?? summary.Preview)?.ReplaceLineEndings(" ") : null;

    // What the agent last said in the chat, or in one turn of it; null when it said nothing or the chat was deleted.
    private string? LastReply(Guid conversationId, Guid? turnId) => _library.Detail(conversationId)?.Messages
        .LastOrDefault(message => message.Role == MessageRoles.Assistant
            && (turnId is null || message.TurnId == turnId)
            && !string.IsNullOrWhiteSpace(message.Content))?.Content;

    private static string Short(string text, int length) => TelegramBot.Shorten(text, length);

    // Sends to every device that asked. Answers null when at least one push service took it, and else why none did.
    private async Task<string?> SendAsync(PushNotice full, PushNotice bare, TimeSpan life)
    {
        var problems = await Task.WhenAll(_web.Store.Subscribers().Select(subscriber => SendAsync(
            subscriber,
            JsonSerializer.Serialize(subscriber.Details ? full : bare, ContractsJsonContext.Default.PushNotice),
            life)));
        return problems.Length == 0 || problems.Any(problem => problem is null) ? null : problems[0];
    }

    // The address is a secret of the device's, so it is never written to the log.
    private async Task<string?> SendAsync(WebSubscription subscriber, string content, TimeSpan life)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var subscription = new PushSubscription { Endpoint = subscriber.Endpoint };
                subscription.SetKey(PushEncryptionKeyName.P256DH, subscriber.P256dh);
                subscription.SetKey(PushEncryptionKeyName.Auth, subscriber.Auth);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
                limit.CancelAfter(LongestWait);
                await _client.RequestPushMessageDeliveryAsync(
                    subscription,
                    // A push service holds anything less back while the phone sleeps, and each of these is shown.
                    new PushMessage(content) { TimeToLive = (int)life.TotalSeconds, Urgency = PushMessageUrgency.High },
                    _authentication,
                    limit.Token);
                return null;
            }
            catch (PushServiceClientException exception) when (exception.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                _web.Store.Gone(subscriber.DeviceId, subscriber.Endpoint);
                _logger.Information("The push service no longer knows the web device {DeviceId}, so it is not sent to again", subscriber.DeviceId);
                return "The phone's subscription is gone.";
            }
            catch (Exception exception) when (!_stopping.IsCancellationRequested)
            {
                var status = (exception as PushServiceClientException)?.StatusCode;
                var mayPass = status is null or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError;
                if (mayPass && attempt == 1)
                {
                    await Task.Delay(Retry, _time, _stopping.Token);
                    continue;
                }

                var problem = status is { } code ? $"The push service answered {(int)code}." : "The push service could not be reached.";
                _logger.Warning("A notification did not reach the web device {DeviceId}: {Reason}", subscriber.DeviceId, problem);
                return problem;
            }
        }
    }
}
