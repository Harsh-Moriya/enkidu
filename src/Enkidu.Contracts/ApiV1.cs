namespace Enkidu.Contracts;

/// <summary>Version 1 of the service API. Every request carries <c>Authorization: Bearer &lt;token&gt;</c>.</summary>
public static class ApiV1
{
    public const int Version = 1;

    public const string Status = "/v1/status";

    /// <summary>
    /// GET answers with a <see cref="WebState"/>. PUT with a <see cref="SetWebRequest"/> saves where the web app is served, and
    /// DELETE turns it off; both answer with what was saved, which applies when the service next starts.
    /// </summary>
    public const string Web = "/v1/web";

    /// <summary>DELETE with <c>?name=</c> removes a device and signs it out.</summary>
    public const string WebDevices = "/v1/web/devices";

    /// <summary>
    /// POST makes the code a new device adds its passkey with, which replaces any that was valid, and answers with a
    /// <see cref="WebPairingCode"/>. It is a 409 while the web app is off.
    /// </summary>
    public const string WebPairing = "/v1/web/pairing";

    /// <summary>
    /// The notifications of the device that asks, so only a signed-in device of the web app has them. GET answers with a
    /// <see cref="WebPushState"/>, PUT takes a <see cref="SubscribePushRequest"/> and DELETE turns them off.
    /// </summary>
    public const string WebPush = "/v1/web/push";

    public const string StopService = "/v1/service/stop";

    /// <summary>PUT sets or unsets the time zone from a <see cref="SetTimeZoneRequest"/>. <see cref="Status"/> says which it is.</summary>
    public const string TimeZone = "/v1/timezone";

    /// <summary>GET gives the <see cref="Contracts.ModelSettings"/>; PATCH changes them from a <see cref="SetModelSettingsRequest"/>.</summary>
    public const string ModelSettings = "/v1/settings/models";

    /// <summary>GET gives the <see cref="ServiceSettings"/>.</summary>
    public const string Settings = "/v1/settings";

    /// <summary>PUT sets the limit on what task runs spend in a day from a <see cref="SetDailyCapRequest"/>.</summary>
    public const string DailyCap = "/v1/settings/daily-cap";

    /// <summary>PUT sets the folder of chats that name none from a <see cref="SetChatFolderRequest"/>.</summary>
    public const string ChatFolder = "/v1/settings/chat-folder";

    /// <summary>
    /// The rules of one policy file: the global one, or with the query's space, agent or both, that of a space or an
    /// agent. GET gives its <see cref="PermissionRules"/>; PUT changes one rule from a <see cref="SetPermissionRequest"/>.
    /// </summary>
    public const string Permissions = "/v1/permissions";

    /// <summary>GET gives the <see cref="MemoryList"/>.</summary>
    public const string Memory = "/v1/memory";

    /// <summary>
    /// One memory file, named by the query's target and, where it has them, space and agent. GET gives its
    /// <see cref="MemoryText"/>; PUT saves a <see cref="SetMemoryRequest"/>.
    /// </summary>
    public const string MemoryFile = "/v1/memory/file";

    /// <summary>GET streams a zip of the home folder and a consistent copy of the database. The secrets are not in it.</summary>
    public const string Backup = "/v1/backup";

    /// <summary>GET lists the models chats can use (<c>?query=</c> words to look for in the id and name, <c>?limit=</c>).</summary>
    public const string Models = "/v1/models";

    /// <summary>
    /// The bot that only sends. GET gives a <see cref="TelegramNotifyStatus"/>, PATCH takes a <see cref="SetTelegramNotifyRequest"/> and
    /// DELETE turns it off.
    /// </summary>
    public const string TelegramNotify = "/v1/telegram/notifications";

    /// <summary>PUT takes a <see cref="SetTelegramTokenRequest"/>.</summary>
    public const string TelegramNotifyToken = TelegramNotify + "/token";

    /// <summary>POST makes a code that pairs the chat it is sent from.</summary>
    public const string TelegramNotifyPairing = TelegramNotify + "/pairing";

    /// <summary>POST sends a message to the paired chat.</summary>
    public const string TelegramNotifyTest = TelegramNotify + "/test";

    /// <summary>GET gives a <see cref="NamedModelList"/> of the models that make pictures.</summary>
    public const string ImageModels = "/v1/image-models";

    /// <summary>
    /// POST takes a recording as the body, its <c>Content-Type</c> saying what kind, and gives a <see cref="SpeechText"/>
    /// (<c>?conversationId=</c> the chat it is said in, if there is one yet). The recording is not kept.
    /// </summary>
    public const string Speech = "/v1/speech";

    /// <summary>GET gives a <see cref="NamedModelList"/> of the models that write out speech.</summary>
    public const string SpeechModels = "/v1/speech-models";

    /// <summary>
    /// GET lists the providers that are used with a key, and whether each key is set and where. The keys are never returned.
    /// </summary>
    public const string Providers = "/v1/providers";

    /// <summary>What is installed as extensions.</summary>
    public const string Extensions = "/v1/extensions";

    /// <summary>PUT stores the key of a provider from a <see cref="SetKeyRequest"/>, replacing any in <c>secrets.env</c>. DELETE removes it.</summary>
    public const string ProviderKeyRoute = Providers + "/{name}/key";

    public static string ProviderKey(string name) => $"{Providers}/{Uri.EscapeDataString(name)}/key";

    /// <summary>GET lists the sign-ins of the vault. The passwords are never returned.</summary>
    public const string Vault = "/v1/vault";

    /// <summary>PUT stores an entry from a <see cref="SetVaultEntryRequest"/>, replacing any of the name. DELETE removes it.</summary>
    public const string VaultEntryRoute = Vault + "/{name}";

    public static string VaultEntry(string name) => $"{Vault}/{Uri.EscapeDataString(name)}";

    /// <summary>
    /// GET says whether the Telegram bot has a token and a paired chat. DELETE takes the token out of <c>secrets.env</c> and forgets the
    /// pairing. The token is never returned.
    /// </summary>
    public const string Telegram = "/v1/telegram";

    /// <summary>PUT stores the bot's token from a <see cref="SetTelegramTokenRequest"/>, after the bot has been reached with it.</summary>
    public const string TelegramToken = Telegram + "/token";

    /// <summary>POST makes a new pairing code, which replaces any code that is valid, and answers with the status.</summary>
    public const string TelegramPairing = Telegram + "/pairing";

    /// <summary>
    /// GET lists the skills in the home folder, and the skill folders left out with the reason. POST makes one from a
    /// <see cref="DefinitionChange"/> (only <c>name</c>, <c>description</c> and <c>instructions</c> apply), and on one skill, named
    /// <c>space:name</c> when it is a space's, PATCH changes or renames it and DELETE removes it into <c>removed/</c> with its folder.
    /// </summary>
    public const string Skills = "/v1/skills";

    /// <summary>
    /// GET lists the knowledge documents (<c>?spaceId=</c> adds that space's, which take the place of one at the same path), and the files
    /// and folders left out with the reason.
    /// </summary>
    public const string Knowledge = "/v1/knowledge";

    /// <summary>
    /// GET returns one knowledge document as a <see cref="KnowledgeText"/>; <c>?spaceId=</c> as for the list. POST writes a new one from a
    /// <see cref="KnowledgeChange"/>, PATCH changes or moves it, and DELETE retires it into <c>removed/</c>; each answers with a <see cref="DefinitionResult"/>.
    /// </summary>
    public const string KnowledgeDocumentRoute = Knowledge + "/{**path}";

    /// <summary>
    /// POST makes the held weekly task that tidies the knowledge, in the space of <c>?spaceId=</c> or for the knowledge that works
    /// everywhere, and answers with a <see cref="DefinitionResult"/>. It is a 409 when the task is already there.
    /// </summary>
    public const string KnowledgeLibrarian = "/v1/knowledge-librarian";

    /// <summary>
    /// POST makes the held weekly task that looks back over the chats for corrections and work that came again and suggests from
    /// them, for the chats of <c>?spaceId=</c> or for those in no space, and answers with a <see cref="DefinitionResult"/>. It is a
    /// 409 when the task is already there.
    /// </summary>
    public const string LearningReview = "/v1/learning-review";

    /// <summary>
    /// GET lists the files agents made and the ones put in the files folders, newest first, as an <see cref="AgentFileList"/>. It first
    /// brings the list in step with the folders, so a file made by a command or put there by hand is in it and one deleted by hand is
    /// <c>missing</c>. <c>?spaceId=</c>, <c>?taskId=</c>, <c>?runId=</c>, <c>?conversationId=</c>, <c>?sentTo=</c> (the files the
    /// user's messages in a chat came with) and <c>?state=</c> narrow it; without a state, the files that are present or missing are
    /// listed.
    /// </summary>
    public const string Files = "/v1/files";

    /// <summary>
    /// GET returns one file as an <see cref="AgentFile"/>. PATCH renames, moves or describes it from an <see cref="AgentFileChange"/>.
    /// DELETE moves it into the <c>removed</c> folder of its files folder, with the time in its name, and marks it removed.
    /// </summary>
    public const string FileRoute = Files + "/{id:guid}";

    /// <summary>GET returns the file's bytes, served with its media type. A file that is missing or removed is a 404.</summary>
    public const string FileContentRoute = Files + "/{id:guid}/content";

    /// <summary>
    /// GET lists the changes made to memory, knowledge, skills, agents and spaces, newest first, as a <see cref="ChangeList"/>. <c>?kind=</c>
    /// (one of <see cref="ChangeKinds"/>), <c>?spaceId=</c> and <c>?limit=</c> (1 to 500, default 50) narrow it.
    /// </summary>
    /// <summary>What was moved aside.</summary>
    public const string Removed = "/v1/removed";

    public const string RemovedPreviewRoute = Removed + "/preview";

    public const string RemovedRestoreRoute = Removed + "/restore";

    public const string RemovedDeleteRoute = Removed + "/delete";

    public const string Changes = "/v1/changes";

    /// <summary>GET returns one change and what it did to the files as a <see cref="ChangeText"/>; a 404 when there is none.</summary>
    public const string ChangeRoute = Changes + "/{id:guid}";

    /// <summary>
    /// POST takes the change back, if what it changed is still as it left it, and answers with a <see cref="DefinitionResult"/>. It is a 404
    /// when there is no such change and a 409 when it cannot be taken back, with the reason in the message.
    /// </summary>
    public const string ChangeUndoRoute = Changes + "/{id:guid}/undo";

    /// <summary>
    /// GET lists the suggestions as a <see cref="SuggestionList"/>, the waiting ones by default, oldest first; <c>?status=</c> (one of
    /// <see cref="SuggestionStatuses"/>) and <c>?spaceId=</c> narrow it. Each waiting one carries the diff it would make now.
    /// </summary>
    public const string Suggestions = "/v1/suggestions";

    /// <summary>PATCH puts new text or a new description in a waiting suggestion, from an <see cref="EditSuggestionRequest"/>.</summary>
    public const string SuggestionRoute = Suggestions + "/{id:guid}";

    /// <summary>
    /// POST applies a waiting suggestion from an <see cref="ApproveSuggestionRequest"/>, and answers with a <see cref="DefinitionResult"/>. It is a
    /// 404 when there is none, a 409 <c>suggestion_decided</c> when it was answered already and a 409 <c>suggestion_changed</c> when the diff is
    /// not the one shown; the message then holds the diff as it is now. Anything else that stops it is a 400 with the reason.
    /// </summary>
    public const string SuggestionApproveRoute = Suggestions + "/{id:guid}/approve";

    /// <summary>POST rejects a waiting suggestion, from a <see cref="RejectSuggestionRequest"/>; the same suggestion is then not made again.</summary>
    public const string SuggestionRejectRoute = Suggestions + "/{id:guid}/reject";

    public static string SuggestionOf(Guid id) => $"{Suggestions}/{id}";

    public static string SuggestionApproveOf(Guid id) => $"{Suggestions}/{id}/approve";

    public static string SuggestionRejectOf(Guid id) => $"{Suggestions}/{id}/reject";

    public static string ChangeOf(Guid id) => $"{Changes}/{id}";

    public static string ChangeUndoOf(Guid id) => $"{Changes}/{id}/undo";

    public static string FileOf(Guid id) => $"{Files}/{id}";

    public static string FileContentOf(Guid id) => $"{Files}/{id}/content";

    public static string KnowledgeDocument(string path) => $"{Knowledge}/{string.Join('/', path.Split('/').Select(Uri.EscapeDataString))}";

    /// <summary>
    /// GET lists the custom tools the user wrote and whether each is trusted (<c>?spaceId=</c> for those a chat in that space
    /// is given; every tool there is without it), and the tool folders left out with the reason.
    /// </summary>
    public const string Tools = "/v1/tools";

    /// <summary>
    /// On one tool (<c>?space=</c> for one of a space): GET returns what its folder holds, PUT writes <c>TOOL.md</c> and a
    /// script and DELETE removes the folder. PUT and DELETE take the passkey in the web app.
    /// </summary>
    public const string ToolRoute = "/v1/tools/{name}";

    /// <summary>GET lists the folders among Enkidu's files that could be installed as custom tools.</summary>
    public const string ToolDrafts = "/v1/tool-drafts";

    /// <summary>GET returns what one of those folders holds (<c>?folder=</c>).</summary>
    public const string ToolDraftFiles = "/v1/tool-drafts/files";

    /// <summary>POST installs one of those folders as a custom tool. It takes the passkey.</summary>
    public const string ToolInstall = "/v1/tool-drafts/install";

    public static string Tool(string name) => $"{Tools}/{Uri.EscapeDataString(name)}";

    /// <summary>
    /// GET lists the MCP servers the user connected and whether each is running (<c>?spaceId=</c> for those a chat in that space
    /// is given; every server there is without it), and the entries of an <c>mcp.yaml</c> left out with the reason. Listing starts none.
    /// </summary>
    public const string Mcp = "/v1/mcp";

    /// <summary>
    /// On one server (<c>?space=</c> for one of a space): GET returns its entry, PUT writes it and stores the secrets given,
    /// and DELETE takes it out. PUT and DELETE take the passkey in the web app.
    /// </summary>
    public const string McpServerRoute = "/v1/mcp/{name}";

    /// <summary>POST connects to the server once, lists its tools and disconnects. It takes the passkey, as it starts the program.</summary>
    public const string McpTryRoute = "/v1/mcp/{name}/try";

    /// <summary>
    /// POST begins signing in to a server at an address, and gives the page to do it on as <see cref="SignInStarted"/>;
    /// DELETE signs out. Both take <c>space</c> as its route does, and the passkey in the web app.
    /// </summary>
    public const string McpSignInRoute = "/v1/mcp/{name}/sign-in";

    /// <summary>GET lists what is signed in to, as an <see cref="AccountList"/>.</summary>
    public const string Accounts = "/v1/accounts";

    /// <summary>
    /// GET gives the Google account as a <see cref="GoogleAccountInfo"/>; DELETE signs out of it and takes the passkey in
    /// the web app.
    /// </summary>
    public const string GoogleAccount = "/v1/accounts/google";

    /// <summary>
    /// POST begins signing in to Google, as a <see cref="GoogleSignInRequest"/> says, and gives the page to do it on as
    /// <see cref="SignInStarted"/>. It takes the passkey in the web app.
    /// </summary>
    public const string GoogleSignIn = "/v1/accounts/google/sign-in";

    /// <summary>PUT switches parts of the Google account on and off, as <see cref="AccountSwitches"/> says. It takes the passkey.</summary>
    public const string GoogleServices = "/v1/accounts/google/services";

    /// <summary>
    /// GET gives the Microsoft account as <see cref="MicrosoftAccountInfo"/>. DELETE forgets the sign-in, or the code that
    /// waits, and takes the passkey in the web app.
    /// </summary>
    public const string MicrosoftAccount = "/v1/accounts/microsoft";

    /// <summary>
    /// POST begins signing in to Microsoft, as a <see cref="MicrosoftSignInRequest"/> says, and gives the code to type on
    /// Microsoft's page as <see cref="MicrosoftCode"/>. The service waits for it. It takes the passkey in the web app.
    /// </summary>
    public const string MicrosoftSignIn = "/v1/accounts/microsoft/sign-in";

    /// <summary>PUT switches parts of the Microsoft account on and off, as <see cref="AccountSwitches"/> says. It takes the passkey.</summary>
    public const string MicrosoftServices = "/v1/accounts/microsoft/services";

    /// <summary>Where another service sends the browser back once the user has signed in there.</summary>
    public const string SignInReturn = "/oauth/callback";

    public static string McpServer(string name) => $"{Mcp}/{Uri.EscapeDataString(name)}";

    public static string McpTry(string name) => $"{McpServer(name)}/try";

    /// <summary>
    /// GET: the agents a chat can be had with, the lead agent first. POST makes one from a <see cref="DefinitionChange"/>.
    /// On one agent, named <c>space:name</c> when it is a space's, GET returns what its file says as a <see cref="DefinitionChange"/>,
    /// PATCH changes or renames it and DELETE removes it.
    /// </summary>
    public const string Agents = "/v1/agents";

    /// <summary>GET lists the spaces. POST makes one, and on one space GET, PATCH and DELETE do as for agents.</summary>
    public const string Spaces = "/v1/spaces";

    /// <summary>
    /// GET: the tasks, with whether each is held, released or done, when it would next run and its newest run
    /// (<c>?spaceId=</c> for the tasks as they are inside a space), and the task files left out with the reason.
    /// POST: makes a task, from a <see cref="TaskChange"/> that names it.
    /// </summary>
    public const string Tasks = "/v1/tasks";

    /// <summary>PATCH: changes or renames a task, from a <see cref="TaskChange"/>. DELETE: removes it, keeping its file.</summary>
    public static string Task(string name) => $"{Tasks}/{Uri.EscapeDataString(name)}";

    /// <summary>POST: releases every held task, and starts those with no time (<c>?spaceId=</c> for those of one space).</summary>
    public const string ReleaseAllTasks = "/v1/tasks/release-all";

    /// <summary>GET with <c>?pending</c>: the questions about calls that are waiting for an answer, in every chat.</summary>
    public const string Approvals = "/v1/approvals";

    /// <summary>GET with <c>?endedAfter=</c> a time: the runs of every task that ended after it, oldest first.</summary>
    public const string Runs = "/v1/runs";

    /// <summary>GET: a stream of server-sent notices about what happens anywhere in the service, which are not stored.</summary>
    public const string Notices = "/v1/notices";

    /// <summary>POST: releases a task. It starts at once if it has no time.</summary>
    public static string ReleaseTask(string name) => $"{Task(name)}/release";

    /// <summary>POST: holds a task, so that no new run starts. A run that is going finishes.</summary>
    public static string HoldTask(string name) => $"{Task(name)}/hold";

    /// <summary>POST: runs a task now, whatever its state, and leaves its state as it is until the run ends.</summary>
    public static string RunTask(string name) => $"{Task(name)}/run";

    /// <summary>GET: the task's runs, newest first.</summary>
    public static string TaskRuns(string name) => $"{Task(name)}/runs";

    public static string Agent(string name) => $"{Agents}/{Uri.EscapeDataString(name)}";

    public static string Space(string name) => $"{Spaces}/{Uri.EscapeDataString(name)}";

    public static string Skill(string name) => $"{Skills}/{Uri.EscapeDataString(name)}";

    /// <summary>GET: what the model calls cost, grouped by <c>by</c> (see <see cref="UsageDimensions"/>) between <c>from</c> and <c>to</c>.</summary>
    public const string Usage = "/v1/usage";

    public const string Conversations = "/v1/conversations";

    /// <summary>
    /// GET lists conversations (<c>?archived=exclude|only|all</c>, <c>?query=</c> to search what was said and the titles,
    /// <c>?limit=</c>), newest first. On one conversation, GET reads it with its messages, PATCH renames or archives it, or sets its model and reasoning level
    /// and DELETE removes it.
    /// </summary>
    public const string ConversationRoute = Conversations + "/{conversationId:guid}";

    /// <summary>POST folds the earlier messages into a summary now. 200 with <see cref="CompactResult"/>; 409 while a reply is waiting or being written.</summary>
    public const string CompactRoute = Conversations + "/{conversationId:guid}/compact";

    /// <summary>The conversation as Markdown.</summary>
    public const string ExportRoute = Conversations + "/{conversationId:guid}/export";

    public static string Conversation(Guid conversationId) => $"{Conversations}/{conversationId}";

    public static string Compact(Guid conversationId) => $"{Conversations}/{conversationId}/compact";

    public static string Export(Guid conversationId) => $"{Conversations}/{conversationId}/export";

    public const string MessagesRoute = Conversations + "/{conversationId:guid}/messages";

    /// <summary>GET serves the bytes of an image sent with a message, as its media type.</summary>
    public const string ImageRoute = Conversations + "/{conversationId:guid}/images/{imageId:guid}";

    public static string Image(Guid conversationId, Guid imageId) => $"{Conversations}/{conversationId}/images/{imageId}";

    /// <summary>
    /// POST keeps the request's body, a file named by <c>?name=</c>, in the chat's working folder, and answers with a
    /// <see cref="ReceivedFile"/>.
    /// </summary>
    public const string UploadRoute = Conversations + "/{conversationId:guid}/files";

    public static string Upload(Guid conversationId, string name) =>
        $"{Conversations}/{conversationId}/files?name={Uri.EscapeDataString(name)}";

    /// <summary>GET serves a file that was sent to the user, as a download.</summary>
    public const string SentRoute = "/v1/sent/{id:guid}";

    public static string Sent(Guid id) => $"/v1/sent/{id}";

    /// <summary>A server-sent event stream. <c>Last-Event-ID</c>, or else <c>?after=</c>, names the last event already seen.</summary>
    public const string EventsRoute = Conversations + "/{conversationId:guid}/events";

    /// <summary>Asks for a turn to be ended early. Its <c>turn.completed</c> event says when it has.</summary>
    public const string CancelTurnRoute = Conversations + "/{conversationId:guid}/turns/{turnId:guid}/cancel";

    /// <summary>Answers an <c>approval.requested</c> event. The first answer wins.</summary>
    public const string ApprovalRoute = Conversations + "/{conversationId:guid}/approvals/{approvalId:guid}";

    public static string Approval(Guid conversationId, Guid approvalId) => $"{Conversations}/{conversationId}/approvals/{approvalId}";

    public static string Messages(Guid conversationId) => $"{Conversations}/{conversationId}/messages";

    public static string CancelTurn(Guid conversationId, Guid turnId) => $"{Conversations}/{conversationId}/turns/{turnId}/cancel";

    public static string Events(Guid conversationId) => $"{Conversations}/{conversationId}/events";
}
