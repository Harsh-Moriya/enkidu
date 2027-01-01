using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Conversations;
using Enkidu.Core.Tasks;
using Enkidu.Core.Telegram;
using Enkidu.Core.Tools;
using Serilog.Core;

namespace Enkidu.Service;

/// <summary>
/// The second Telegram bot, which only sends: messages the user asked for, task reports and word of what waits for them. It
/// reads what is sent to it only while a code waits to pair it, and nothing afterwards.
/// </summary>
internal sealed class TelegramNotifier : IAsyncDisposable
{
    private static readonly TimeSpan LongestRetry = TimeSpan.FromMinutes(1);

    private readonly TelegramApi _api;
    private readonly TelegramStore _store;
    private readonly TelegramBot _bot;
    private readonly Secrets _secrets;
    private readonly NoticeFeed _notices;
    private readonly ConversationLibrary _library;
    private readonly WaitingApprovals _waiting;
    private readonly TaskRuns _runs;
    private readonly TaskStore _tasks;
    private readonly string? _app;
    private readonly TimeProvider _time;
    private readonly Logger _logger;
    private readonly TimeSpan _retry;
    private readonly Lock _gate = new();
    private readonly PairingCode _pairing;
    // What was told of already, so that a question caught up on and announced is told once.
    private readonly HashSet<Guid> _told = [];
    private CancellationTokenSource _stopping = new();
    private Task _following = Task.CompletedTask;
    private Task _listening = Task.CompletedTask;
    private bool _listens;
    private string? _userName;
    private string? _problem;

    /// <param name="bot">The chat bot, which sends a report's files for this one too.</param>
    /// <param name="app">The web app's address, which messages link to; null when there is no app.</param>
    public TelegramNotifier(
        TelegramApi api, TelegramStore store, TelegramBot bot, Secrets secrets, NoticeFeed notices, ConversationLibrary library,
        WaitingApprovals waiting, TaskRuns runs, TaskStore tasks, string? app, TimeProvider time, Logger logger, TimeSpan retry)
    {
        _api = api;
        _store = store;
        _bot = bot;
        _secrets = secrets;
        _notices = notices;
        _library = library;
        _waiting = waiting;
        _runs = runs;
        _tasks = tasks;
        _app = app?.TrimEnd('/');
        _time = time;
        _logger = logger;
        _retry = retry;
        _pairing = new PairingCode(time);
    }

    private bool Configured => _secrets.Find(Secrets.TelegramNotifyTokenName) is not null;

    private long? Chat => Configured && long.TryParse(_store.Get(TelegramStore.NotifyChatKey), out var chat) ? chat : null;

    private bool WhenAsked => _store.Get(TelegramStore.NotifyAskedKey) != "off";

    private bool Reports => _store.Get(TelegramStore.NotifyReportsKey) != "off";

    private bool Approvals => _store.Get(TelegramStore.NotifyApprovalsKey) == "on";

    /// <summary>Whether the agent can message the user now.</summary>
    public bool CanNotify => Chat is not null && WhenAsked;

    /// <summary>Whether task reports go out through this bot, and so not through the chat bot.</summary>
    public bool SendsReports => Chat is not null && Reports;

    public TelegramNotifyStatus Status()
    {
        var configured = Configured;
        lock (_gate)
        {
            return new TelegramNotifyStatus(
                configured,
                !configured ? null : _secrets.IsFromEnvironment(Secrets.TelegramNotifyTokenName) ? KeySources.Environment : KeySources.File,
                configured ? _userName : null,
                Chat is not null,
                configured ? _pairing.Open : null,
                configured ? _problem : null,
                WhenAsked,
                Reports,
                Approvals);
        }
    }

    /// <summary>Takes the token that was checked in place of any other. A bot that is a different one has to be paired again.</summary>
    public async Task UseTokenAsync(string token, string userName)
    {
        await StopAsync();
        if (_secrets.Find(Secrets.TelegramNotifyTokenName) != token)
        {
            _store.ClearNotifications();
        }

        _secrets.Set(Secrets.TelegramNotifyTokenName, token);
        lock (_gate)
        {
            _userName = userName;
            _problem = null;
        }

        Start();
    }

    /// <summary>Takes the token and everything kept for this bot out.</summary>
    public async Task RemoveAsync()
    {
        await StopAsync();
        _secrets.Remove(Secrets.TelegramNotifyTokenName);
        _store.ClearNotifications();
        lock (_gate)
        {
            _userName = null;
            _problem = null;
        }

        Start();
    }

    /// <summary>Makes a code to send to the bot, and listens for it until it arrives or runs out.</summary>
    public TelegramNotifyStatus StartPairing()
    {
        lock (_gate)
        {
            _pairing.Make();
            if (!_listens)
            {
                _listens = true;
                var stopping = _stopping.Token;
                _listening = Task.Run(() => ListenForCodeAsync(stopping));
            }
        }

        return Status();
    }

    /// <summary>Sets what is sent; what is not given stays as it is.</summary>
    public void Choose(bool? whenAsked, bool? reports, bool? approvals)
    {
        foreach (var (key, chosen) in new[]
        {
            (TelegramStore.NotifyAskedKey, whenAsked), (TelegramStore.NotifyReportsKey, reports), (TelegramStore.NotifyApprovalsKey, approvals),
        })
        {
            if (chosen is { } on)
            {
                _store.Set(key, on ? "on" : "off");
            }
        }
    }

    /// <summary>Sends a message, for <c>notify_user</c> and the test.</summary>
    /// <exception cref="ToolException">There is no chat to send it to, or Telegram did not get it.</exception>
    public async Task SendAsync(string message, CancellationToken cancellationToken)
    {
        if (Chat is not { } chat)
        {
            throw new ToolException("No chat is paired with the bot that sends notifications.");
        }

        try
        {
            await SayAsync(chat, message, markdown: true, cancellationToken);
        }
        catch (TelegramException exception)
        {
            throw new ToolException($"Telegram did not take the message: {Describe(exception)}");
        }
        catch (Exception exception) when (exception is HttpRequestException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new ToolException("Telegram could not be reached, so the message was not sent.");
        }
    }

    // Telegram answered, and turned the bot or the message away, which trying again at once does not change.
    private static bool TurnedAway(Exception exception) =>
        exception is TelegramException refusal && (refusal.IsRejectedToken || refusal.Code is 400 or 403);

    // Everything but a file goes through here, so that the settings page says when Telegram turns it away.
    private async Task SayAsync(long chat, string text, bool markdown, CancellationToken stopping)
    {
        try
        {
            await TelegramBot.SayAsync(_api, chat, _secrets.Redact(text), markdown, _logger, stopping);
        }
        catch (TelegramException exception) when (TurnedAway(exception))
        {
            lock (_gate)
            {
                _problem = $"Telegram did not take a message: {Describe(exception)}";
            }

            throw;
        }

        lock (_gate)
        {
            _problem = null;
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            var stopping = _stopping.Token;
            _following = Task.Run(() => FollowAsync(stopping));
        }
    }

    private async Task StopAsync()
    {
        Task following;
        Task listening;
        lock (_gate)
        {
            _stopping.Cancel();
            _pairing.Withdraw();
            following = _following;
            listening = _listening;
        }

        await Task.WhenAll(following, listening);
        lock (_gate)
        {
            _stopping.Dispose();
            _stopping = new CancellationTokenSource();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _stopping.Dispose();
    }

    // The reason may name the address, which holds the token.
    private string Describe(Exception exception) => _secrets.Redact(exception.Message);

    private async Task ListenForCodeAsync(CancellationToken stopping)
    {
        var offset = 0L;
        var confirmed = 0L;
        var paired = 0L;
        var failures = 0;
        try
        {
            while (true)
            {
                var wait = 0;
                lock (_gate)
                {
                    if (paired == 0 && _pairing.Open is { } open)
                    {
                        wait = (int)Math.Clamp((open.ExpiresAt - _time.GetUtcNow()).TotalSeconds, 0, 25);
                    }
                    else if (confirmed == offset)
                    {
                        _listens = false;
                        break;
                    }
                }

                // Asking from past an update takes it off Telegram's queue. That is done for the last ones too, once the
                // code is done with, or the guesses at this code would count against the next.
                IReadOnlyList<TelegramUpdate> updates;
                try
                {
                    updates = await _api.GetUpdatesAsync(offset, wait, stopping);
                }
                // A lost connection or a busy Telegram passes, so neither a waiting code nor a paired chat is dropped for it.
                catch (Exception exception) when ((paired != 0 || wait > 0) && !stopping.IsCancellationRequested
                    && !TurnedAway(exception) && exception is not TelegramException { IsConflict: true })
                {
                    _logger.Warning("The bot that sends notifications could not be listened to: {Reason}", Describe(exception));
                    if (paired != 0)
                    {
                        lock (_gate)
                        {
                            _listens = false;
                        }

                        break;
                    }

                    lock (_gate)
                    {
                        _problem = $"The bot could not be reached: {Describe(exception)}";
                    }

                    await Task.Delay(Backoff(failures++), _time, stopping);
                    continue;
                }

                if (failures > 0)
                {
                    failures = 0;
                    lock (_gate)
                    {
                        _problem = null;
                    }
                }

                confirmed = offset;
                foreach (var update in updates)
                {
                    offset = update.Id + 1;
                    if (update.Message is { Private: true, Text: { } text } message
                        && text.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries) is ["/pair", var code])
                    {
                        lock (_gate)
                        {
                            paired = paired == 0 && _pairing.Take(code.Trim()) ? message.ChatId : paired;
                        }
                    }
                }
            }

            if (paired != 0)
            {
                _store.Set(TelegramStore.NotifyChatKey, paired.ToString());
                // Runs that ended before this are not news to the chat that was just paired.
                _store.Set(TelegramStore.NotifyRunsKey, Stamp(_time.GetUtcNow()));
                _logger.Information("A chat was paired with the bot that sends notifications");
                // Apart from the pairing, which is done whether or not this arrives.
                try
                {
                    await SendAsync("Paired. I only send, and never read what you write here.", stopping);
                }
                catch (ToolException unsent)
                {
                    lock (_gate)
                    {
                        _problem = $"The chat is paired, but the message saying so was not sent. {unsent.Message}";
                    }

                    _logger.Warning("The pairing with the bot that sends notifications could not be confirmed: {Reason}", Describe(unsent));
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            lock (_gate)
            {
                _listens = false;
            }
        }
        catch (Exception exception)
        {
            lock (_gate)
            {
                _listens = false;
                _pairing.Withdraw();
                _problem = exception is TelegramException { IsConflict: true }
                    ? "Another program is receiving this bot's messages, or a webhook is set on it. Only one may."
                    : $"The bot could not be paired: {Describe(exception)}";
            }

            _logger.Warning("The bot that sends notifications could not be paired: {Reason}", Describe(exception));
        }
    }

    private TimeSpan Backoff(int failures) => TimeSpan.FromTicks(Math.Min(LongestRetry.Ticks, _retry.Ticks << Math.Min(failures, 10)));

    // Follows what happens in the service, and after a failure lists what was missed.
    private async Task FollowAsync(CancellationToken stopping)
    {
        var failures = 0;
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                if (Configured && _userName is null)
                {
                    await NameAsync(stopping);
                }

                await foreach (var notice in _notices.FollowAsync(stopping))
                {
                    await TellAsync(notice, stopping);
                    failures = 0;
                }

                return;
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                lock (_gate)
                {
                    if (_userName is null)
                    {
                        _problem = $"The bot could not be reached: {Describe(exception)}";
                    }
                }

                _logger.Warning("A notification could not be sent: {Reason}", Describe(exception));
            }

            try
            {
                await Task.Delay(Backoff(failures++), _time, stopping);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    // Asks Telegram what the bot is called. A token it refuses does not stop the following: the reports that then cannot be
    // sent have to be handed to the chat bot.
    private async Task NameAsync(CancellationToken stopping)
    {
        try
        {
            var name = await TelegramBot.CheckAsync(_api, stopping);
            lock (_gate)
            {
                _userName = name;
                _problem = null;
            }
        }
        catch (TelegramException exception) when (TurnedAway(exception))
        {
            lock (_gate)
            {
                _problem = $"The bot could not be reached: {Describe(exception)}";
            }

            _logger.Warning("Telegram refused the bot that sends notifications: {Reason}", Describe(exception));
        }
    }

    private async Task TellAsync(Notice notice, CancellationToken stopping)
    {
        if (Chat is not { } chat)
        {
            return;
        }

        switch (notice.Type)
        {
            case NoticeTypes.Ready:
                foreach (var question in _waiting.List().Where(question => question.Task is not null || !question.Watched))
                {
                    await TellOfAsync(chat, question, stopping);
                }

                if (DateTimeOffset.TryParse(_store.Get(TelegramStore.NotifyRunsKey), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var after))
                {
                    foreach (var report in _runs.ReportsEndedAfter(after))
                    {
                        await ReportAsync(chat, report, stopping);
                    }
                }

                break;
            // As for the phone's other notifications: a task's question always comes, any other when nobody is looking at its chat.
            case NoticeTypes.ApprovalRequested when notice.Question is { } question && (question.Task is not null || !question.Watched):
                await TellOfAsync(chat, question, stopping);
                break;
            case NoticeTypes.ChatUnwatched:
                foreach (var question in _waiting.List().Where(question => question.ConversationId == notice.ConversationId))
                {
                    await TellOfAsync(chat, question, stopping);
                }

                break;
            case NoticeTypes.RunEnded when notice.Run is { } report:
                await ReportAsync(chat, report, stopping);
                break;
            case NoticeTypes.SignInEnded when notice.Account is { } account:
                await SayAsync(chat, $"The sign-in to {account} has ended. Sign in again in the web app, under More, Accounts.", markdown: false, stopping);
                break;
        }
    }

    // Only that something waits and where: what is to be run or changed is read and answered in the app.
    private async Task TellOfAsync(long chat, PendingApproval question, CancellationToken stopping)
    {
        if (!Approvals || _told.Contains(question.ApprovalId))
        {
            return;
        }

        var where = question.Task is { } task ? $"Task {task}" : Title(question.ConversationId);
        var what = question.Kind == PendingKinds.Question ? "You are asked a question." : "A call waits for your approval.";
        try
        {
            await SayAsync(chat, $"{what}\n{where}{Link(question.ConversationId)}", markdown: false, stopping);
        }
        // It goes on waiting in the app, and the reports behind it are not held up.
        catch (TelegramException exception) when (TurnedAway(exception))
        {
            _logger.Warning("Telegram would not take word of what waits: {Reason}", Describe(exception));
            return;
        }

        _told.Add(question.ApprovalId);
    }

    private async Task ReportAsync(long chat, TaskRunReport report, CancellationToken stopping)
    {
        var run = report.Run;
        if (run.EndedAt is not { } ended
            || (DateTimeOffset.TryParse(_store.Get(TelegramStore.NotifyRunsKey), System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var after) && ended <= after))
        {
            return;
        }

        // Noted as told while the chat bot reports, so that it is not reported late when this one takes over.
        if (!Reports)
        {
            _store.Set(TelegramStore.NotifyRunsKey, Stamp(ended));
            return;
        }

        var reply = run.ConversationId is { } conversation
            ? _library.Detail(conversation)?.Messages
                .LastOrDefault(message => message.Role == MessageRoles.Assistant && !string.IsNullOrWhiteSpace(message.Content))?.Content
            : null;
        var text = TelegramBot.ReportText(report, reply) + (run.ConversationId is { } opened ? Link(opened) : "");
        try
        {
            await SayAsync(chat, text, markdown: true, stopping);
            _tasks.ReportSent(run.Id);
        }
        catch (Exception exception) when (!stopping.IsCancellationRequested)
        {
            _tasks.ReportFailed(run.Id, Describe(exception));
            // The chat bot left the report to this one, so it is told when Telegram turns this one away.
            if (TurnedAway(exception)
                && await _bot.ReportInsteadAsync(report, () => _store.Set(TelegramStore.NotifyRunsKey, Stamp(ended)), stopping))
            {
                return;
            }

            // A message Telegram will not take is given up, or every later report would wait behind it.
            if (exception is not TelegramException { Code: 400 })
            {
                throw;
            }

            _logger.Warning("The report of run {RunId} was refused, so it is given up: {Reason}", run.Id, Describe(exception));
        }

        _store.Set(TelegramStore.NotifyRunsKey, Stamp(ended));
        // After the run is noted as told, so that a file that fails cannot have the report sent again.
        if (run.Files is { Count: > 0 })
        {
            await _bot.AttachAsync(_api, chat, run, replies: false, stopping);
        }
    }

    private static string Stamp(DateTimeOffset at) => at.ToString("O", System.Globalization.CultureInfo.InvariantCulture);

    private string Link(Guid conversationId) => _app is null ? "" : $"\n\n{_app}/#/chat/{conversationId}";

    private string Title(Guid conversationId) =>
        _library.Summary(conversationId) is { } summary && (summary.Title ?? summary.Preview) is { } title
            ? $"Chat: {TelegramBot.Shorten(title.ReplaceLineEndings(" "), 60)}"
            : "A chat";
}
