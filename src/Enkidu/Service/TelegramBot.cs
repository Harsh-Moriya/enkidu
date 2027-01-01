using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Enkidu.Client;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Tasks;
using Enkidu.Core.Telegram;
using Enkidu.Core.Tools;
using Serilog.Core;

namespace Enkidu.Service;

/// <summary>
/// The Telegram bot, a client of the service's own API: it takes the messages of one paired private chat, posts them to the current
/// conversation and sends the answers back. It polls for updates, so the service needs no public address.
/// </summary>
internal sealed partial class TelegramBot : IAsyncDisposable
{
    private const int RecentChats = 8;

    private const string SwitchPrefix = "c:";

    private const string ApprovalPrefix = "a:";

    // Before the options chosen, in a button that sends them as the answer and in one that only marks them.
    private const char ChoicePrefix = 's';

    private const char MarkPrefix = 't';

    // The button that stands where the answers were, once a question is settled; pressing it does nothing.
    private const string SettledData = "x";

    // The most of a question's summary or a run's reply that one message carries.
    private const int ShownLength = 1500;

    // Documents sent after one report; more would bury the chat.
    private const int MostAttached = 10;

    private const int RecentFiles = 10;

    private const string FilePrefix = "f:";

    private static readonly TimeSpan LongestRetry = TimeSpan.FromMinutes(1);

    private readonly TelegramApi _api;
    private readonly TelegramStore _store;
    private readonly TaskStore _runs;
    private readonly Secrets _secrets;
    private readonly Func<Uri> _service;
    private readonly TimeProvider _time;
    private readonly Logger _logger;
    private readonly TimeSpan _retry;
    // Whether the bot that only sends reports the task runs, so that this one does not.
    private readonly Func<bool> _reportsElsewhere;
    private readonly Lock _gate = new();
    // The files send_file got to the phone, as they were then, so that a run's report does not send them a second time.
    private readonly ConcurrentDictionary<(string Path, long Length, DateTime Written), bool> _sentFiles = new();
    private readonly List<Task> _followers = [];
    private readonly PairingCode _pairing;
    private CancellationTokenSource? _running;
    private Task? _polling;
    private Task? _noticing;
    private string? _problem;
    private string? _userName;
    private ServiceClient? _client;
    private string? _clientToken;

    /// <param name="service">Where the service listens, known once it is up.</param>
    /// <param name="retry">How long to wait before trying Telegram again after a failure, doubling up to a minute.</param>
    public TelegramBot(
        TelegramApi api, TelegramStore store, TaskStore runs, Secrets secrets, Func<Uri> service, TimeProvider time, Logger logger,
        TimeSpan retry, Func<bool> reportsElsewhere)
    {
        _reportsElsewhere = reportsElsewhere;
        _pairing = new PairingCode(time);
        _api = api;
        _store = store;
        _runs = runs;
        _secrets = secrets;
        _service = service;
        _time = time;
        _logger = logger;
        _retry = retry;
    }

    [GeneratedRegex(@"^\d{3,}:[A-Za-z0-9_-]{20,}$")]
    private static partial Regex TokenShape();

    // ##### Setting the bot up #####

    /// <summary>What is wrong with the text as a bot token, or null. The token goes into addresses, so nothing else may pass.</summary>
    public static string? TokenProblem(string token) => TokenShape().IsMatch(token)
        ? null
        : "That is not a bot token. BotFather gives one that looks like 123456789:ABCdef...";

    /// <summary>Asks Telegram who the bot is, to learn that the token works.</summary>
    /// <returns>The bot's user name.</returns>
    public static async Task<string> CheckAsync(TelegramApi probe, CancellationToken cancellationToken) =>
        (await probe.GetMeAsync(cancellationToken)).UserName;

    public TelegramStatus Status()
    {
        var configured = _secrets.Find(Secrets.TelegramTokenName) is not null;
        lock (_gate)
        {
            var pairing = _pairing.Open;
            return new TelegramStatus(
                configured,
                !configured ? null : _secrets.IsFromEnvironment(Secrets.TelegramTokenName) ? KeySources.Environment : KeySources.File,
                configured ? _userName : null,
                configured && _store.Get(TelegramStore.ChatKey) is not null,
                configured ? pairing : null,
                configured ? _problem : null);
        }
    }

    /// <summary>Makes a code to send to the bot, replacing any that is valid. A chat sends it with <c>/pair</c>.</summary>
    public TelegramStatus StartPairing()
    {
        lock (_gate)
        {
            _pairing.Make();
        }

        return Status();
    }

    /// <summary>Takes the token that was checked in place of any other. A bot that is a different one has to be paired again.</summary>
    public async Task UseTokenAsync(string token, string userName)
    {
        await StopAsync();
        if (_secrets.Find(Secrets.TelegramTokenName) != token)
        {
            _store.Clear();
            lock (_gate)
            {
                _pairing.Withdraw();
            }
        }

        _secrets.Set(Secrets.TelegramTokenName, token);
        lock (_gate)
        {
            _userName = userName;
            _problem = null;
        }

        Start();
    }

    /// <summary>Takes the token and everything that was paired out, and stops the bot.</summary>
    public async Task RemoveAsync()
    {
        await StopAsync();
        _secrets.Remove(Secrets.TelegramTokenName);
        _store.Clear();
        lock (_gate)
        {
            _pairing.Withdraw();
            _userName = null;
            _problem = null;
        }
    }

    // ##### Running #####

    /// <summary>Starts polling when there is a token, and does nothing when it is polling already.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_polling is not null || _secrets.Find(Secrets.TelegramTokenName) is null)
            {
                return;
            }

            _running = new CancellationTokenSource();
            var stopping = _running.Token;
            _polling = Task.Run(() => PollAsync(stopping));
            _noticing = Task.Run(() => NoticesAsync(stopping));
        }
    }

    public async Task StopAsync()
    {
        Task? polling;
        Task? noticing;
        Task[] followers;
        lock (_gate)
        {
            _running?.Cancel();
            polling = _polling;
            noticing = _noticing;
            followers = [.. _followers];
        }

        if (polling is not null)
        {
            await polling;
        }

        if (noticing is not null)
        {
            await noticing;
        }

        await Task.WhenAll(followers);
        lock (_gate)
        {
            _running?.Dispose();
            _running = null;
            _polling = null;
            _noticing = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _client?.Dispose();
    }

    private static readonly IReadOnlyList<(string Command, string Description)> Commands =
    [
        ("new", "Start a new chat"), ("chats", "Switch to a recent chat"), ("stop", "Stop the reply being written"),
        ("tasks", "List the tasks"), ("run", "Run a task now"), ("files", "Get a recent file"),
        ("pending", "Ask again what waits for you"), ("help", "What I can do"),
    ];

    private async Task PollAsync(CancellationToken stopping)
    {
        var registered = false;
        var failures = 0;
        var offset = long.TryParse(_store.Get(TelegramStore.OffsetKey), out var saved) ? saved : 0;
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                if (_userName is null)
                {
                    _userName = await CheckAsync(_api, stopping);
                }

                if (!registered)
                {
                    registered = true;
                    await RegisterCommandsAsync(stopping);
                }

                foreach (var update in await _api.GetUpdatesAsync(offset, waitSeconds: 25, stopping))
                {
                    await HandleAsync(update, stopping);
                    offset = update.Id + 1;
                    _store.Set(TelegramStore.OffsetKey, offset.ToString());
                }

                failures = 0;
                SetProblem(null);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                return;
            }
            catch (TelegramException exception) when (exception.IsRejectedToken)
            {
                SetProblem("Telegram does not accept the bot token. Set a new one with `enkidu telegram setup`.");
                _logger.Warning("Telegram does not accept the bot token, so the bot is not polling");
                return;
            }
            catch (Exception exception)
            {
                SetProblem(exception is TelegramException { IsConflict: true }
                    ? "Another program is receiving this bot's messages, or a webhook is set on it. Only one may."
                    : $"Telegram could not be reached: {Describe(exception)}");
                _logger.Warning("Telegram polling failed: {Reason}", Describe(exception));
                var wait = exception is TelegramException { RetryAfter: { } after }
                    ? TimeSpan.FromSeconds(after)
                    : TimeSpan.FromTicks(Math.Min(LongestRetry.Ticks, _retry.Ticks << Math.Min(failures++, 10)));
                try
                {
                    await Task.Delay(wait, _time, stopping);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    // The menu is a convenience: a bot without it still works, so a failure is only noted.
    private async Task RegisterCommandsAsync(CancellationToken stopping)
    {
        try
        {
            await _api.SetCommandsAsync(Commands, stopping);
        }
        catch (Exception exception) when (!stopping.IsCancellationRequested)
        {
            _logger.Warning("Telegram did not take the list of commands: {Reason}", Describe(exception));
        }
    }

    private void SetProblem(string? problem)
    {
        lock (_gate)
        {
            _problem = problem;
        }
    }

    // What can be said or logged about a failure: the address holds the token, so only the reason is used.
    private string Describe(Exception exception) => _secrets.Redact(exception.Message);

    // ##### Handling what arrives #####

    private async Task HandleAsync(TelegramUpdate update, CancellationToken stopping)
    {
        try
        {
            if (update.Message is { } message)
            {
                await HandleMessageAsync(message, stopping);
            }
            else if (update.Callback is { } callback)
            {
                await HandleCallbackAsync(callback, stopping);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !stopping.IsCancellationRequested)
        {
            // One update that cannot be dealt with must not stop the ones after it.
            _logger.Warning("A Telegram update could not be dealt with: {Reason}", Describe(exception));
            if ((update.Message?.ChatId ?? update.Callback?.ChatId) is { } chat && IsPaired(chat))
            {
                await TrySayAsync(chat, exception is ServiceException ? exception.Message : "That did not work.", stopping);
            }
        }
    }

    private bool IsPaired(long chatId) => _store.Get(TelegramStore.ChatKey) == chatId.ToString();

    private async Task HandleMessageAsync(TelegramMessage message, CancellationToken stopping)
    {
        var (command, argument) = ParseCommand(message.Text);
        if (!message.Private || !IsPaired(message.ChatId))
        {
            if (message.Private && command == "pair" && TryPair(message.ChatId, argument))
            {
                await SendAsync(message.ChatId, "Paired. Send a message to talk to Enkidu. /help lists what else I do.", stopping);
                return;
            }

            // What a stranger wrote is not logged.
            _logger.Information("Dropped a Telegram message from a chat that is not paired");
            return;
        }

        switch (command)
        {
            case null:
                await RelayAsync(message, stopping);
                break;
            case "start" or "help":
                await SendAsync(message.ChatId, Help, stopping);
                break;
            case "new":
                await NewChatAsync(message.ChatId, stopping);
                break;
            case "chats":
                await ListChatsAsync(message.ChatId, stopping);
                break;
            case "stop":
                await StopTurnAsync(message.ChatId, stopping);
                break;
            case "tasks":
                await ListTasksAsync(message.ChatId, stopping);
                break;
            case "run":
                await RunTaskAsync(message.ChatId, argument, stopping);
                break;
            case "files":
                await ListRecentFilesAsync(message.ChatId, stopping);
                break;
            case "pending":
                await ListPendingAsync(message.ChatId, stopping);
                break;
            default:
                await SendAsync(message.ChatId, "I do not know that command. /help lists them.", stopping);
                break;
        }
    }

    private const string Help =
        "Send a message to talk to Enkidu in the current chat, or reply to one of my messages to carry on with its chat. A photo or a file goes with its caption.\n\n"
        + "/new starts a new chat\n/chats lists recent chats to switch to\n/stop stops the reply being written\n"
        + "/tasks lists the tasks\n/run <task> runs a task now\n/files lists recent files to get one\n"
        + "/pending asks again what is waiting for your answer\n\n"
        + "A call that needs your approval, and how each task run went, arrive here as their own messages.";

    // A command is text that starts with a slash: its name, without the bot's own name that a group adds, and what follows.
    private static (string? Command, string Argument) ParseCommand(string? text)
    {
        if (text is not ['/', ..])
        {
            return (null, "");
        }

        var parts = text[1..].Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length == 0 ? ("", "") : (parts[0].Split('@')[0].ToLowerInvariant(), parts.Length > 1 ? parts[1] : "");
    }

    private bool TryPair(long chatId, string given)
    {
        lock (_gate)
        {
            if (!_pairing.Take(given))
            {
                return false;
            }
        }

        _store.Set(TelegramStore.ChatKey, chatId.ToString());
        // Runs that ended before this are not news to the chat that was just paired.
        _store.Set(TelegramStore.RunsKey, _time.GetUtcNow().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        _logger.Information("A Telegram chat was paired");
        return true;
    }

    // ##### Chats #####

    private async Task RelayAsync(TelegramMessage message, CancellationToken stopping)
    {
        var text = message.Text ?? message.Caption ?? "";
        var carries = message.Photos.Count > 0 || message.File is not null;
        if (text.Length == 0 && !carries)
        {
            await SendAsync(message.ChatId, "I can read text, photos and files.", stopping);
            return;
        }

        // A reply to a question that is waiting for words is its answer, and goes no further.
        if (!carries && message.ReplyTo is { } asked && _store.ApprovalOf(message.ChatId, asked) is { } approvalId
            && await AnswerQuestionAsync(message.ChatId, approvalId, text, stopping))
        {
            return;
        }

        var images = new List<ImageInput>();
        if (message.Photos.Count > 0)
        {
            // The largest size that Telegram lets a bot download.
            var photo = message.Photos.Where(size => size.Bytes is null || size.Bytes <= TelegramApi.FileLimit).MaxBy(size => size.Width * size.Height);
            if (photo is null || await _api.DownloadAsync(photo.FileId, stopping) is not { } bytes)
            {
                await SendAsync(message.ChatId, "That photo is too big for me to download.", stopping);
                return;
            }

            images.Add(new ImageInput("image/jpeg", Convert.ToBase64String(bytes)));
        }

        byte[]? file = null;
        if (message.File is { } sent)
        {
            // Telegram refuses a download over the limit with an error, so the size it gave is looked at first.
            file = sent.Bytes > TelegramApi.FileLimit ? null : await _api.DownloadAsync(sent.FileId, stopping);
            if (file is null)
            {
                await SendAsync(message.ChatId, "That file is too big for me to download: the most is 20 MB.", stopping);
                return;
            }
        }

        var client = Client();
        // A reply carries on with the chat of the message it answers, which then becomes the current one.
        var conversationId = message.ReplyTo is { } replied && _store.ConversationOf(message.ChatId, replied) is { } known
            ? known
            : await CurrentAsync(client, stopping);
        _store.Set(TelegramStore.CurrentKey, conversationId.ToString());
        // The chat asked something and goes no further without an answer, so what is written to it is one. What carries a file is a message.
        if (!carries && (await client.ListPendingApprovalsAsync(stopping)).Items.FirstOrDefault(waiting => waiting.ConversationId == conversationId && waiting.Kind == PendingKinds.Question) is { } open
            && await AnswerQuestionAsync(message.ChatId, open.ApprovalId, text, stopping))
        {
            return;
        }

        var conversation = await client.GetConversationAsync(conversationId, stopping);
        var after = conversation.LastEventSeq;
        if (file is not null)
        {
            if (await SaveAsync(message.ChatId, conversation.Summary.WorkingDirectory, message.File!.Name, file, stopping) is not { } path)
            {
                return;
            }

            var note = ReceivedFiles.Note(path, file.Length);
            text = text.Length > 0 ? $"{text}\n\n{note}" : $"{note}\nNo message came with it, so ask the user what to do with it.";
        }

        // Noted first, as the turn can ask for approval before the post returns, and the card has to know this chat is written to here.
        _store.Remember(message.ChatId, message.Id, conversationId, "sent");
        var posted = await client.PostMessageAsync(conversationId, text, stopping, images.Count > 0 ? images : null);
        Follow(AnswerAsync(message.ChatId, conversationId, posted.TurnId, after));
    }

    // Keeps a file that was sent in the chat's working folder. Says why when it cannot, and returns where it is when it can.
    private async Task<string?> SaveAsync(long chat, string? folder, string name, byte[] content, CancellationToken stopping)
    {
        if (folder is null)
        {
            await SendAsync(chat, "This chat has no folder to keep files in. /new starts one that has.", stopping);
            return null;
        }

        try
        {
            return await ReceivedFiles.SaveAsync(folder, ReceivedFiles.SafeName(name), content, stopping);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ToolException)
        {
            // Only the kind of failure, as its message holds the file's name.
            _logger.Warning("A file received over Telegram could not be saved: {Problem}", exception.GetType().Name);
            await SendAsync(chat, "I could not save that file.", stopping);
            return null;
        }
    }

    // ##### Recent files #####

    private async Task ListRecentFilesAsync(long chatId, CancellationToken stopping)
    {
        var files = (await Client().ListFilesAsync(stopping, $"?state={FileStates.Present}")).Items.Take(RecentFiles).ToList();
        if (files.Count == 0)
        {
            await SendAsync(chatId, "There are no files yet.", stopping);
            return;
        }

        var buttons = files
            .Select(file => (IReadOnlyList<TelegramButton>)[new TelegramButton(Label(file), FilePrefix + file.Id)])
            .ToList();
        await _api.SendMessageAsync(chatId, "Which file?", stopping, buttons);
    }

    // The path below the files folder tells apart files of one name. A long one keeps its end, which names the file.
    private static string Label(AgentFile file)
    {
        var below = file.Path.StartsWith("files/", StringComparison.Ordinal) ? file.Path["files/".Length..] : file.Path.Split('/', 4)[^1];
        var name = file.Space is null ? below : $"{file.Space}: {below}";
        return name.Length > 40 ? "…" + name[^40..] : name;
    }

    private async Task SendListedFileAsync(long chatId, Guid id, CancellationToken stopping)
    {
        const string Gone = "That file is not there any more.";
        var client = Client();
        var file = (await client.ListFilesAsync(stopping, $"?state={FileStates.Present}")).Items.FirstOrDefault(file => file.Id == id);
        if (file is null)
        {
            await SendAsync(chatId, Gone, stopping);
        }
        else if (file.SizeBytes == 0)
        {
            await SendAsync(chatId, $"{file.Name} is empty, and Telegram does not take an empty file.", stopping);
        }
        else if (file.SizeBytes > TelegramApi.UploadLimit)
        {
            await SendAsync(chatId, $"{file.Name} is over {TelegramApi.UploadLimit / (1024 * 1024)} MB, too large to send.", stopping);
        }
        else
        {
            var folder = Directory.CreateTempSubdirectory("enkidu-file-");
            try
            {
                await SendCopyAsync(client, _api, chatId, file, Path.Combine(folder.FullName, "file"), stopping);
            }
            catch (ServiceException)
            {
                await SendAsync(chatId, Gone, stopping);
            }
            finally
            {
                folder.Delete(recursive: true);
            }
        }
    }

    // Fetched from the service, which refuses a file that a link now leads astray, and then sent.
    private async Task<long> SendCopyAsync(
        ServiceClient client, TelegramApi api, long chat, AgentFile file, string copy, CancellationToken stopping)
    {
        await client.DownloadFileAsync(file.Id, copy, stopping);
        return await UploadAsync(api, chat, copy, file.Name, caption: null, stopping);
    }

    // ##### Sending files #####

    /// <summary>Sends a file to the paired chat, for the <c>send_file</c> tool.</summary>
    /// <exception cref="ToolException">Nothing is paired, or Telegram did not get the file.</exception>
    public async Task SendFileAsync(string fullPath, string? caption, CancellationToken cancellationToken)
    {
        if (_secrets.Find(Secrets.TelegramTokenName) is null || !long.TryParse(_store.Get(TelegramStore.ChatKey), out var chat))
        {
            throw new ToolException("No phone is paired with Enkidu, so the file cannot be sent.");
        }

        try
        {
            var sent = Stamp(fullPath);
            await UploadAsync(_api, chat, fullPath, Path.GetFileName(fullPath), caption, cancellationToken);
            _sentFiles.TryAdd(sent, true);
        }
        catch (TelegramException exception)
        {
            throw new ToolException($"Telegram did not take the file: {Describe(exception)}");
        }
        catch (Exception exception) when (exception is HttpRequestException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new ToolException("Telegram could not be reached, so the file was not sent.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ToolException($"{fullPath} could not be read.");
        }
    }

    // Waits once when Telegram says to, as several files in a row can be too many for it.
    private async Task<long> UploadAsync(
        TelegramApi api, long chat, string path, string name, string? caption, CancellationToken stopping)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var content = File.OpenRead(path);
                return await api.SendDocumentAsync(chat, name, content, caption, stopping);
            }
            catch (TelegramException exception) when (attempt == 1 && exception.RetryAfter is { } after && after <= LongestRetry.TotalSeconds)
            {
                await Task.Delay(TimeSpan.FromSeconds(after), _time, stopping);
            }
        }
    }

    // What tells one state of a file from another, without reading it.
    private static (string Path, long Length, DateTime Written) Stamp(string fullPath)
    {
        var file = new FileInfo(Sandbox.Real(fullPath));
        return (file.FullName, file.Exists ? file.Length : 0, file.LastWriteTimeUtc);
    }

    /// <summary>The run's files, as documents after its report, to the chat of either bot.</summary>
    /// <param name="api">The bot that sends them.</param>
    /// <param name="replies">Whether a reply to one of them carries on the run's chat, which only the chat bot takes.</param>
    internal async Task AttachAsync(TelegramApi api, long chat, TaskRunInfo run, bool replies, CancellationToken stopping)
    {
        var client = Client();
        var attached = new List<AgentFile>();
        var leftOut = new List<string>();
        var more = 0;
        foreach (var file in (await client.ListFilesAsync(stopping, $"?runId={run.Id}")).Items
            .Where(file => file.State == FileStates.Present).OrderBy(file => file.Path, StringComparer.Ordinal))
        {
            if (file.SizeBytes == 0)
            {
                leftOut.Add($"{file.Name} (empty)");
            }
            else if (file.SizeBytes > TelegramApi.UploadLimit)
            {
                leftOut.Add($"{file.Name} (over {TelegramApi.UploadLimit / (1024 * 1024)} MB)");
            }
            else if (file.FullPath is { } path && _sentFiles.ContainsKey(Stamp(path)))
            {
                continue;
            }
            else if (attached.Count == MostAttached)
            {
                more++;
            }
            else
            {
                attached.Add(file);
            }
        }

        if (more > 0)
        {
            leftOut.Add(more == 1 ? "1 more file" : $"{more} more files");
        }

        var failed = new List<string>();
        var folder = Directory.CreateTempSubdirectory("enkidu-report-");
        try
        {
            var copy = Path.Combine(folder.FullName, "file");
            foreach (var file in attached)
            {
                try
                {
                    var sent = await SendCopyAsync(client, api, chat, file, copy, stopping);
                    if (replies && run.ConversationId is { } conversation)
                    {
                        _store.Remember(chat, sent, conversation, "report");
                    }
                }
                catch (Exception exception) when (exception is TelegramException { IsRejectedToken: false }
                    or HttpRequestException or IOException or UnauthorizedAccessException or ServiceException
                    || (exception is OperationCanceledException && !stopping.IsCancellationRequested))
                {
                    failed.Add(file.Name);
                    // Only the kind, as the message of a file's failure can name it.
                    _logger.Warning(
                        "A file of task run {RunId} could not be sent: {Reason}",
                        run.Id, exception is TelegramException ? Describe(exception) : exception.GetType().Name);
                }
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }

        var notes = new List<string>();
        if (leftOut.Count > 0)
        {
            notes.Add($"Not attached: {string.Join(", ", leftOut)}.");
        }

        if (failed.Count > 0)
        {
            notes.Add($"Could not send {string.Join(", ", failed)}.");
        }

        if (notes.Count > 0)
        {
            foreach (var sent in await SayAsync(api, chat, string.Join('\n', notes), markdown: false, _logger, stopping))
            {
                if (replies && run.ConversationId is { } conversation)
                {
                    _store.Remember(chat, sent, conversation, "report");
                }
            }
        }
    }

    private async Task<Guid> CurrentAsync(ServiceClient client, CancellationToken stopping)
    {
        if (Guid.TryParse(_store.Get(TelegramStore.CurrentKey), out var current))
        {
            try
            {
                await client.GetConversationAsync(current, stopping);
                return current;
            }
            catch (ServiceException)
            {
                // The chat was deleted, so there is a new one.
            }
        }

        return (await client.CreateConversationAsync(workingDirectory: null, stopping)).Id;
    }

    private async Task NewChatAsync(long chatId, CancellationToken stopping)
    {
        var created = await Client().CreateConversationAsync(workingDirectory: null, stopping);
        _store.Set(TelegramStore.CurrentKey, created.Id.ToString());
        await SendAsync(chatId, "Started a new chat. What would you like to do?", stopping);
    }

    private async Task ListChatsAsync(long chatId, CancellationToken stopping)
    {
        var chats = await Client().ListConversationsAsync(ArchiveFilters.Exclude, query: null, RecentChats, stopping);
        if (chats.Count == 0)
        {
            await SendAsync(chatId, "There are no chats yet. Send a message to start one.", stopping);
            return;
        }

        var current = Guid.TryParse(_store.Get(TelegramStore.CurrentKey), out var id) ? id : (Guid?)null;
        var buttons = chats
            .Select(chat => (IReadOnlyList<TelegramButton>)[new TelegramButton(Label(chat, chat.Id == current), SwitchPrefix + chat.Id)])
            .ToList();
        await _api.SendMessageAsync(chatId, "Which chat?", stopping, buttons);
    }

    private static string Label(ConversationSummary chat, bool current)
    {
        var name = (chat.Title ?? chat.Preview ?? "Untitled").ReplaceLineEndings(" ");
        return (current ? "• " : "") + (name.Length > 40 ? name[..40] + "…" : name);
    }

    private async Task HandleCallbackAsync(TelegramCallback callback, CancellationToken stopping)
    {
        if (!IsPaired(callback.ChatId))
        {
            await _api.AnswerCallbackAsync(callback.Id, stopping);
            _logger.Information("Dropped a Telegram button press from a chat that is not paired");
            return;
        }

        if (callback.Data.StartsWith(ApprovalPrefix, StringComparison.Ordinal))
        {
            await AnswerApprovalAsync(callback, stopping);
            return;
        }

        await _api.AnswerCallbackAsync(callback.Id, stopping);

        if (callback.Data.StartsWith(FilePrefix, StringComparison.Ordinal) && Guid.TryParse(callback.Data[FilePrefix.Length..], out var fileId))
        {
            await SendListedFileAsync(callback.ChatId, fileId, stopping);
        }
        else if (callback.Data.StartsWith(SwitchPrefix, StringComparison.Ordinal) && Guid.TryParse(callback.Data[SwitchPrefix.Length..], out var id))
        {
            try
            {
                var chat = (await Client().GetConversationAsync(id, stopping)).Summary;
                _store.Set(TelegramStore.CurrentKey, id.ToString());
                await SendAsync(callback.ChatId, $"Now in: {Label(chat, current: false)}", stopping);
            }
            catch (ServiceException)
            {
                await SendAsync(callback.ChatId, "That chat is gone.", stopping);
            }
        }
    }

    private async Task StopTurnAsync(long chatId, CancellationToken stopping)
    {
        var client = Client();
        if (Guid.TryParse(_store.Get(TelegramStore.CurrentKey), out var current)
            && (await client.GetConversationAsync(current, stopping)).Active is { } turn)
        {
            await client.CancelTurnAsync(current, turn.TurnId, stopping);
            await SendAsync(chatId, "Stopped.", stopping);
            return;
        }

        await SendAsync(chatId, "Nothing is being written in this chat.", stopping);
    }

    // ##### Tasks #####

    private async Task ListTasksAsync(long chatId, CancellationToken stopping)
    {
        var tasks = (await Client().ListTasksAsync(stopping)).Items;
        await SendAsync(
            chatId,
            tasks.Count == 0 ? "There are no tasks." : string.Join('\n', tasks.Select(task => TaskLine(task, _time.LocalTimeZone))),
            stopping);
    }

    /// <summary>A task on one line: its state, when it runs next or what it missed, and how it last ran.</summary>
    /// <param name="local">The service's time zone, which is that of a task that names none.</param>
    internal static string TaskLine(TaskInfo task, TimeZoneInfo local)
    {
        // A time is said in the task's own zone, which is the one its user chose it in.
        var zone = task.TimeZone is { } named && TimeZoneInfo.TryFindSystemTimeZoneById(named, out var own) ? own : local;
        string Shown(DateTimeOffset at) => string.Create(
            System.Globalization.CultureInfo.InvariantCulture, $"{TimeZoneInfo.ConvertTime(at, zone):yyyy-MM-dd HH:mm} {zone.Id}");

        List<string> said = [task.Status];
        if (task.Missed)
        {
            said.Add($"missed {task.At![..16].Replace('T', ' ')} {zone.Id}: it will not run by itself");
        }
        else if (task.NextDue is { } due)
        {
            said.Add($"{(task.Status == TaskStatuses.Released ? "next" : "set for")} {Shown(due)}");
        }

        if (task.LastRun is { } run)
        {
            said.Add(run.Status is TaskRunStatuses.Queued or TaskRunStatuses.Running
                ? $"{run.Status} now"
                : $"last run {run.Status} {Shown(run.EndedAt ?? run.CreatedAt)}");
        }

        return $"{task.Name}: {task.Title} ({string.Join(", ", said)})";
    }

    private async Task RunTaskAsync(long chatId, string name, CancellationToken stopping)
    {
        if (name.Length == 0)
        {
            await SendAsync(chatId, "Which task? /tasks lists them.", stopping);
            return;
        }

        await SendAsync(chatId, (await Client().ActOnTasksAsync(ApiV1.RunTask(name), stopping)).Message, stopping);
    }

    // ##### Questions and reports #####

    // Follows what happens in the service, and reconnects when the stream drops, listing what was missed each time.
    private async Task NoticesAsync(CancellationToken stopping)
    {
        var failures = 0;
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                await foreach (var notice in Client().FollowNoticesAsync(stopping))
                {
                    await TellAsync(notice, stopping);
                    failures = 0;
                }
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                _logger.Warning("The notices of the service could not be followed or told: {Reason}", Describe(exception));
            }

            try
            {
                await Task.Delay(TimeSpan.FromTicks(Math.Min(LongestRetry.Ticks, _retry.Ticks << Math.Min(failures++, 10))), _time, stopping);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task TellAsync(Notice notice, CancellationToken stopping)
    {
        if (!long.TryParse(_store.Get(TelegramStore.ChatKey), out var chat))
        {
            return;
        }

        switch (notice.Type)
        {
            case NoticeTypes.Ready:
                await CatchUpAsync(chat, stopping);
                break;
            case NoticeTypes.ApprovalRequested when notice.Question is { } question:
                if (ReachesPhone(question))
                {
                    await AskAsync(chat, question, stopping);
                }

                break;
            case NoticeTypes.ChatUnwatched when notice.ConversationId is { } unwatched:
                // The user left the chat with a question open, so it is put to them here.
                foreach (var waiting in (await Client().ListPendingApprovalsAsync(stopping)).Items.Where(waiting => waiting.ConversationId == unwatched))
                {
                    await AskAsync(chat, waiting, stopping);
                }

                break;
            case NoticeTypes.ApprovalResolved when notice.ApprovalId is { } settled:
                await SettleAsync(settled, notice.Outcome ?? ApprovalStatuses.Expired, notice.Kind == PendingKinds.Question, stopping);
                break;
            case NoticeTypes.RunEnded when notice.Run is { } run:
                await ReportAsync(chat, run, stopping);
                break;
        }
    }

    // A question about a task's run, or about a chat that is driven from here, always comes; any other only when nobody is looking at its chat.
    internal static bool ReachesPhone(PendingApproval question, bool driven) => question.Task is not null || driven || !question.Watched;

    private bool ReachesPhone(PendingApproval question) => ReachesPhone(question, _store.IsDriven(question.ConversationId));

    // What the bot missed while it could not hear the service: questions still waiting, and runs that ended.
    private async Task CatchUpAsync(long chat, CancellationToken stopping)
    {
        var client = Client();
        foreach (var question in (await client.ListPendingApprovalsAsync(stopping)).Items.Where(ReachesPhone))
        {
            await AskAsync(chat, question, stopping);
        }

        if (!DateTimeOffset.TryParse(_store.Get(TelegramStore.RunsKey), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var after))
        {
            // A chat paired before runs were reported has no past to catch up on.
            _store.Set(TelegramStore.RunsKey, _time.GetUtcNow().ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            return;
        }

        foreach (var run in (await client.ListRunsEndedAfterAsync(after, stopping)).Items)
        {
            await ReportAsync(chat, run, stopping);
        }
    }

    // Puts a question to the user with the answers as buttons, unless it was put already.
    private async Task AskAsync(long chat, PendingApproval question, CancellationToken stopping, bool again = false)
    {
        if (!again && _store.MessagesOfApproval(question.ApprovalId).Count > 0)
        {
            return;
        }

        string? where;
        if (question.Task is { } task)
        {
            where = $"Task {task}";
        }
        // A question is answered by writing, which reaches only the current chat; a call is answered by its buttons from anywhere.
        else if (question.Kind == PendingKinds.Question
            ? _store.Get(TelegramStore.CurrentKey) == question.ConversationId.ToString()
            : _store.IsDriven(question.ConversationId))
        {
            // The chat is the one being written to here, and its title is the user's own first message, which reads as the request sent again.
            where = null;
        }
        else
        {
            try
            {
                var summary = (await Client().GetConversationAsync(question.ConversationId, stopping)).Summary;
                where = $"Chat: {Shorten((summary.Title ?? summary.Preview ?? "Untitled").ReplaceLineEndings(" "), 60)}";
            }
            catch (ServiceException)
            {
                where = "A chat";
            }
        }

        var text = AskText(question, where, _time.LocalTimeZone);
        long sent;
        try
        {
            sent = await SendHtmlAsync(_api, chat, text, _logger, stopping, Answers(question));
        }
        // Questions go out before reports, so one Telegram will not take is passed over, or no report would get past it.
        // It goes on waiting, and is answered in a terminal.
        catch (TelegramException exception) when (exception.Code == 400)
        {
            _logger.Warning("The question {ApprovalId} was refused, so it is not on the phone: {Reason}", question.ApprovalId, Describe(exception));
            return;
        }

        _store.Remember(chat, sent, question.ConversationId, "approval", question.ApprovalId);
    }

    // A question in words, or a call that needs approval with what it will do set apart as code. One in the chat being written to does not say where.
    internal static string AskText(PendingApproval question, string? where, TimeZoneInfo zone)
    {
        var asking = question.Kind == PendingKinds.Question;
        var summary = Shorten(question.Summary, ShownLength);
        var text = asking
            ? $"{(where is null ? "" : $"<b>{TelegramText.Escape(where)}</b> asks you:\n\n")}{TelegramText.Format(summary)}{Details(question.Choices)}\n\n{HowToAnswer(question.Choices, here: where is null)}"
            : $"<b>{TelegramText.Escape(question.Tool)}</b> waits for your approval.\n{(where is null ? "" : $"{TelegramText.Escape(where)}\n")}\n{Described(summary)}";
        return question.ExpiresAt is { } expires
            ? $"{text}\n\n<i>{(asking ? "It goes unanswered" : "It is declined")} if nobody answers by {TimeZoneInfo.ConvertTime(expires, zone):yyyy-MM-dd HH:mm zzz}.</i>"
            : text;
    }

    // What the options mean, where the buttons, which have room for the labels only, do not say it.
    private static string Details(QuestionChoices? choices) =>
        choices is null || choices.Options.All(option => option.Detail is null)
            ? ""
            : "\n\n" + string.Join('\n', choices.Options.Select(option =>
                $"• <b>{TelegramText.Escape(option.Label)}</b>{(option.Detail is null ? "" : $": {TelegramText.Escape(option.Detail)}")}"));

    private static string HowToAnswer(QuestionChoices? choices, bool here)
    {
        var write = here ? "write your answer" : "reply to this message to answer";
        return choices switch
        {
            null => $"{char.ToUpperInvariant(write[0])}{write[1..]}.",
            { Several: true } => $"Choose any and press Answer, or {write} in your own words.",
            _ => $"Choose one, or {write} in your own words.",
        };
    }

    // The first line says what it is; the lines after it are what it would run or change.
    private static string Described(string summary)
    {
        var lines = summary.ReplaceLineEndings("\n").Split('\n', 2);
        return lines.Length == 1 || lines[1].Trim().Length == 0
            ? TelegramText.Escape(lines[0])
            : $"{TelegramText.Escape(lines[0])}\n<pre>{TelegramText.Escape(lines[1].TrimEnd())}</pre>";
    }

    // The buttons that answer a question; the one for the rest of the chat only where that applies. A question to the user has one for each
    // option and one to leave it. Options are named by the bits of a number, which a button carries, so that what is chosen so far is in the message itself.
    internal static List<IReadOnlyList<TelegramButton>> Answers(PendingApproval question, int chosen = 0)
    {
        if (question.Kind == PendingKinds.Question)
        {
            var several = question.Choices?.Several == true;
            List<IReadOnlyList<TelegramButton>> rows =
            [
                .. (question.Choices?.Options ?? []).Select((option, index) => (IReadOnlyList<TelegramButton>)
                [
                    several
                        ? new($"{((chosen & (1 << index)) == 0 ? "▫️" : "✅")} {option.Label}", $"{ApprovalPrefix}{question.ApprovalId}:{MarkPrefix}{chosen ^ (1 << index)}")
                        : new(option.Label, $"{ApprovalPrefix}{question.ApprovalId}:{ChoicePrefix}{1 << index}"),
                ]),
            ];
            TelegramButton leave = new("Leave unanswered", $"{ApprovalPrefix}{question.ApprovalId}:n");
            rows.Add(chosen == 0 ? [leave] : [new("Answer", $"{ApprovalPrefix}{question.ApprovalId}:{ChoicePrefix}{chosen}"), leave]);
            return rows;
        }

        List<TelegramButton> row = [new("Yes", $"{ApprovalPrefix}{question.ApprovalId}:y")];
        if (question.CanGrant)
        {
            row.Add(new("Yes, for this chat", $"{ApprovalPrefix}{question.ApprovalId}:a"));
        }

        row.Add(new("No", $"{ApprovalPrefix}{question.ApprovalId}:n"));
        return [row];
    }

    // Takes the words as the answer to the question, if it is still waiting for one. Says whether they were taken for it.
    private async Task<bool> AnswerQuestionAsync(long chat, Guid approvalId, string text, CancellationToken stopping)
    {
        if ((await Client().ListPendingApprovalsAsync(stopping)).Items.FirstOrDefault(waiting => waiting.ApprovalId == approvalId && waiting.Kind == PendingKinds.Question) is not { } question)
        {
            return false;
        }

        if (text.Length > ApprovalAnswers.LongestReply)
        {
            await SendAsync(chat, $"That is too long to send as an answer: the most is {ApprovalAnswers.LongestReply} characters.", stopping);
            return true;
        }

        bool taken;
        try
        {
            taken = await Client().AnswerApprovalAsync(question.ConversationId, approvalId, ApprovalAnswers.Reply, stopping, text);
        }
        catch (ServiceException)
        {
            taken = false;
        }

        if (!taken)
        {
            await SendAsync(chat, "That question was answered already, or is over.", stopping);
        }

        return true;
    }

    private async Task AnswerApprovalAsync(TelegramCallback callback, CancellationToken stopping)
    {
        // a:<question>:<y, a or n>, or the options chosen after the letter that says what to do with them
        var parts = callback.Data.Split(':');
        if (parts is [_, _, [MarkPrefix or ChoicePrefix, .. var bits]] && int.TryParse(bits, out var chosen) && Guid.TryParse(parts[1], out var asked))
        {
            await ChooseAsync(callback, asked, chosen, send: parts[2][0] == ChoicePrefix, stopping);
            return;
        }

        var answer = parts is [_, _, "y"] ? ApprovalAnswers.Yes : parts is [_, _, "a"] ? ApprovalAnswers.YesForChat : parts is [_, _, "n"] ? ApprovalAnswers.No : null;
        if (answer is null || !Guid.TryParse(parts[1], out var approvalId) || _store.ConversationOf(callback.ChatId, callback.MessageId) is not { } conversationId)
        {
            await _api.AnswerCallbackAsync(callback.Id, stopping, "I do not know that question any more.");
            return;
        }

        bool taken;
        try
        {
            taken = await Client().AnswerApprovalAsync(conversationId, approvalId, answer, stopping);
        }
        catch (ServiceException)
        {
            taken = false;
        }

        await _api.AnswerCallbackAsync(callback.Id, stopping, taken ? "Sent." : "It was answered already, or is over.");
    }

    // Marks the options that are chosen so far, or sends them as the answer.
    private async Task ChooseAsync(TelegramCallback callback, Guid approvalId, int chosen, bool send, CancellationToken stopping)
    {
        const string Over = "It was answered already, or is over.";
        if ((await Client().ListPendingApprovalsAsync(stopping)).Items.FirstOrDefault(waiting => waiting.ApprovalId == approvalId) is not { Choices: { } choices } question)
        {
            await _api.AnswerCallbackAsync(callback.Id, stopping, Over);
            return;
        }

        if (!send)
        {
            try
            {
                await _api.EditButtonsAsync(callback.ChatId, callback.MessageId, Answers(question, chosen), stopping);
            }
            catch (TelegramException exception) when (exception.Code == 400)
            {
                // Pressed twice before the first press showed, so the buttons are already so.
            }

            await _api.AnswerCallbackAsync(callback.Id, stopping);
            return;
        }

        bool taken;
        try
        {
            var words = QuestionChoices.Words(choices.Options.Where((_, index) => (chosen & (1 << index)) != 0));
            taken = await Client().AnswerApprovalAsync(question.ConversationId, approvalId, ApprovalAnswers.Reply, stopping, words);
        }
        catch (ServiceException)
        {
            taken = false;
        }

        await _api.AnswerCallbackAsync(callback.Id, stopping, taken ? "Sent." : Over);
    }

    // Takes the answers off a question that was settled, and says how it was.
    private async Task SettleAsync(Guid approvalId, string outcome, bool question, CancellationToken stopping)
    {
        var label = outcome switch
        {
            ApprovalStatuses.Approved => question ? "Answered" : "Approved",
            ApprovalStatuses.Denied => question ? "Left unanswered" : "Declined",
            _ => "Nobody answered in time",
        };
        foreach (var (chat, message) in _store.MessagesOfApproval(approvalId))
        {
            try
            {
                await _api.EditButtonsAsync(chat, message, [[new TelegramButton(label, SettledData)]], stopping);
            }
            catch (TelegramException exception) when (!exception.IsRejectedToken)
            {
                // A message that was deleted or that already shows this has nothing to take off.
                _logger.Information("A Telegram question could not be marked as settled: {Reason}", Describe(exception));
            }
        }
    }

    private async Task ListPendingAsync(long chat, CancellationToken stopping)
    {
        var waiting = (await Client().ListPendingApprovalsAsync(stopping)).Items;
        if (waiting.Count == 0)
        {
            await SendAsync(chat, "Nothing is waiting for your answer.", stopping);
            return;
        }

        foreach (var question in waiting)
        {
            await AskAsync(chat, question, stopping, again: true);
        }
    }

    // Says how a run went, with what the agent last said, and carries on in the run's chat when it is replied to.
    internal async Task ReportAsync(long chat, TaskRunReport report, CancellationToken stopping)
    {
        var run = report.Run;
        if (run.EndedAt is not { } ended
            || (DateTimeOffset.TryParse(_store.Get(TelegramStore.RunsKey), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var after) && ended <= after))
        {
            return;
        }

        // Noted as told, so that it is not reported late when the other bot stops reporting.
        if (_reportsElsewhere())
        {
            _store.Set(TelegramStore.RunsKey, ended.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
            return;
        }

        await SayReportAsync(chat, report, stopping);
        _store.Set(TelegramStore.RunsKey, ended.ToString("O", System.Globalization.CultureInfo.InvariantCulture));

        // After the run is noted as told, so that a file that fails cannot have the report sent again.
        if (run.Files is { Count: > 0 })
        {
            await AttachAsync(_api, chat, run, replies: true, stopping);
        }
    }

    /// <summary>Sends a report, and its files, that the bot that only sends was turned away with.</summary>
    /// <param name="said">Called once the words are sent, before the files.</param>
    /// <returns>False when no chat is paired with this bot.</returns>
    internal async Task<bool> ReportInsteadAsync(TaskRunReport report, Action said, CancellationToken stopping)
    {
        if (_secrets.Find(Secrets.TelegramTokenName) is null || !long.TryParse(_store.Get(TelegramStore.ChatKey), out var chat))
        {
            return false;
        }

        await SayReportAsync(chat, report, stopping);
        said();
        if (report.Run.Files is { Count: > 0 })
        {
            await AttachAsync(_api, chat, report.Run, replies: true, stopping);
        }

        return true;
    }

    private async Task SayReportAsync(long chat, TaskRunReport report, CancellationToken stopping)
    {
        var run = report.Run;
        var reply = run.ConversationId is { } conversationId ? await LastReplyAsync(conversationId, stopping) : null;
        try
        {
            await SendAsync(chat, ReportText(report, reply), stopping, run.ConversationId, "report", markdown: true);
            _runs.ReportSent(run.Id);
        }
        catch (Exception exception) when (!stopping.IsCancellationRequested)
        {
            _runs.ReportFailed(run.Id, Describe(exception));
            // A message Telegram will not take is given up, or every later report would wait behind it. Anything else,
            // such as a lost network or a blocked bot, can pass, so the report is tried again.
            if (exception is not TelegramException { Code: 400 })
            {
                throw;
            }

            _logger.Warning("The report of run {RunId} was refused, so it is given up: {Reason}", run.Id, Describe(exception));
        }
    }

    internal static string ReportText(TaskRunReport report, string? reply)
    {
        var run = report.Run;
        var text = new StringBuilder($"**Task {report.Task} {Said(run.Status)}.**");
        if (run.Reason is { Length: > 0 } reason)
        {
            text.Append('\n').Append(reason);
        }

        if (reply is not null)
        {
            text.Append("\n\n").Append(Shorten(reply, ShownLength));
        }

        if (run.Files is { Count: > 0 } files)
        {
            text.Append("\n\nFiles: ").Append(string.Join(", ", files));
        }

        return text.ToString();
    }

    internal static string Said(string status) => status switch
    {
        TaskRunStatuses.Completed => "is done",
        TaskRunStatuses.Failed => "failed",
        TaskRunStatuses.Skipped => "was skipped",
        _ => "was stopped",
    };

    private async Task<string?> LastReplyAsync(Guid conversationId, CancellationToken stopping)
    {
        try
        {
            return (await Client().GetConversationAsync(conversationId, stopping)).Messages
                .LastOrDefault(message => message is { Role: MessageRoles.Assistant } && !string.IsNullOrWhiteSpace(message.Content))?.Content;
        }
        catch (ServiceException)
        {
            // The run's chat was deleted, so the report goes without it.
            return null;
        }
    }

    internal static string Shorten(string text, int length) =>
        text.Length <= length ? text : text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)] + "…";

    // ##### Answers #####

    // Follows the turn the message started, and sends what the agent said at its end, with "typing" shown in the meantime.
    private async Task AnswerAsync(long chatId, Guid conversationId, Guid turnId, long after)
    {
        var stopping = CurrentStop();
        using var done = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        var typing = TypeAsync(chatId, done.Token);
        try
        {
            string? reply = null;
            await foreach (var entry in Client().FollowAsync(conversationId, after, stopping))
            {
                if (entry.Type == EventTypes.MessageCompleted && entry.Data.Deserialize(ContractsJsonContext.Default.MessageData) is
                    { Role: MessageRoles.Assistant } said && said.TurnId == turnId && !string.IsNullOrWhiteSpace(said.Content))
                {
                    reply = said.Content;
                }
                else if (entry.Type == EventTypes.TurnCompleted
                    && entry.Data.Deserialize(ContractsJsonContext.Default.TurnCompletedData) is { } completed && completed.TurnId == turnId)
                {
                    await SendAsync(chatId, EndOf(completed, reply), stopping, conversationId, markdown: completed.Status == TurnStatuses.Completed);
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            _logger.Warning("The answer in conversation {ConversationId} could not be followed: {Reason}", conversationId, Describe(exception));
        }
        finally
        {
            await done.CancelAsync();
            await typing;
        }
    }

    private static string EndOf(TurnCompletedData completed, string? reply) => completed.Status switch
    {
        TurnStatuses.Completed => reply ?? "The agent finished without writing anything.",
        TurnStatuses.Interrupted => "That was stopped before it was done.",
        _ => $"That did not work: {completed.Error?.Message ?? "the reply failed"}",
    };

    private async Task TypeAsync(long chatId, CancellationToken done)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(4), _time);
        try
        {
            do
            {
                try
                {
                    await _api.SendTypingAsync(chatId, done);
                }
                catch (Exception exception) when (exception is TelegramException or HttpRequestException)
                {
                    // Showing that something is happening is not worth a failure.
                }
            }
            while (await timer.WaitForNextTickAsync(done));
        }
        catch (OperationCanceledException)
        {
        }
    }

    // Markdown in the text is shown as formatting, which is how models write.
    private async Task SendAsync(
        long chatId, string text, CancellationToken stopping, Guid? conversationId = null, string kind = "reply", bool markdown = false)
    {
        foreach (var piece in markdown ? TelegramText.Html(text) : TelegramText.Split(text))
        {
            var sent = markdown ? await SendHtmlAsync(_api, chatId, piece, _logger, stopping) : await _api.SendMessageAsync(chatId, piece, stopping);
            if (conversationId is { } conversation)
            {
                _store.Remember(chatId, sent, conversation, kind);
            }
        }
    }

    /// <summary>Says something through either bot, split to fit, and gives the numbers of the messages.</summary>
    internal static async Task<IReadOnlyList<long>> SayAsync(
        TelegramApi api, long chat, string text, bool markdown, Logger logger, CancellationToken stopping)
    {
        var sent = new List<long>();
        foreach (var piece in markdown ? TelegramText.Html(text) : TelegramText.Split(text))
        {
            sent.Add(markdown ? await SendHtmlAsync(api, chat, piece, logger, stopping) : await api.SendMessageAsync(chat, piece, stopping));
        }

        return sent;
    }

    // Telegram is told the text is HTML. When it will not read it, the words go without the formatting, which is better than none.
    private static async Task<long> SendHtmlAsync(
        TelegramApi api, long chatId, string html, Logger logger, CancellationToken stopping,
        IReadOnlyList<IReadOnlyList<TelegramButton>>? buttons = null)
    {
        try
        {
            return await api.SendMessageAsync(chatId, html, stopping, buttons, html: true);
        }
        catch (TelegramException exception) when (exception.IsBadFormatting)
        {
            logger.Information("Telegram would not read the formatting of a message, so it was sent as plain text");
            return await api.SendMessageAsync(chatId, TelegramText.Plain(html), stopping, buttons);
        }
    }

    private async Task TrySayAsync(long chatId, string text, CancellationToken stopping)
    {
        try
        {
            await SendAsync(chatId, text, stopping);
        }
        catch (Exception exception) when (exception is TelegramException or HttpRequestException)
        {
            _logger.Warning("A Telegram message could not be sent: {Reason}", Describe(exception));
        }
    }

    private CancellationToken CurrentStop()
    {
        lock (_gate)
        {
            return _running?.Token ?? new CancellationToken(canceled: true);
        }
    }

    private void Follow(Task follower)
    {
        lock (_gate)
        {
            _followers.Add(follower);
        }

        _ = follower.ContinueWith(
            finished =>
            {
                lock (_gate)
                {
                    _followers.Remove(finished);
                }
            },
            TaskScheduler.Default);
    }

    // The client of this service, made again when the API token changes.
    private ServiceClient Client()
    {
        var token = _secrets.CurrentApiToken(_clientToken ?? "");
        lock (_gate)
        {
            if (_client is null || token != _clientToken)
            {
                _client?.Dispose();
                _client = new ServiceClient(new ServiceEndpoint(_service(), token));
                _clientToken = token;
            }

            return _client;
        }
    }
}
