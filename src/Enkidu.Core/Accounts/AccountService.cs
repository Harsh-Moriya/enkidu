namespace Enkidu.Core.Accounts;

/// <summary>
/// A part of an account, served to agents as an MCP server of its own: by Google for a Google account, and by Enkidu for a
/// Microsoft one.
/// </summary>
/// <param name="Account">The name the account's sign-in is kept under.</param>
/// <param name="Id">The part of the account, as the switch for it is named.</param>
/// <param name="Server">What the model calls its server.</param>
/// <param name="Title">What the user reads.</param>
/// <param name="Description">What the model is told the server is for.</param>
/// <param name="Scopes">The rights it is signed in with.</param>
/// <param name="Tools">
/// Its tools, which Enkidu does not ask about itself, as the server asks before one of them sends, shares or trashes; a tool
/// that is not listed here is asked about like any other server's.
/// </param>
public sealed record AccountService(
    string Account, string Id, string Server, string Title, string Description, IReadOnlyList<string> Scopes, IReadOnlyList<string> Tools)
{
    private const string Scope = "https://www.googleapis.com/auth/";

    private const string Graph = "https://graph.microsoft.com/";

    public static IReadOnlyList<AccountService> All { get; } =
    [
        new(Google.Key, "gmail", "gmail", "Gmail", "The user's own Gmail: search and read mail, draft, send, label and trash it.",
            [Scope + "gmail.readonly", Scope + "gmail.compose", Scope + "gmail.modify"],
            [
                "apply_sensitive_message_label", "apply_sensitive_thread_label", "create_draft", "create_label", "forward", "get_draft",
                "get_message", "get_thread", "label_message", "label_thread", "list_drafts", "list_filters", "list_labels",
                "mark_message_spam", "mark_thread_spam", "reply", "search_threads", "send_message", "trash_message", "trash_thread",
                "unlabel_message", "unlabel_thread", "unmark_message_spam", "unmark_thread_spam", "untrash_message", "untrash_thread",
                "update_draft", "update_label", "update_message_labels",
            ]),
        new(Google.Key, "drive", "google-drive", "Drive", "The user's own Google Drive: search, read, make and share files.",
            [Scope + "drive.readonly", Scope + "drive.file"],
            [
                "add_comment_reply", "copy_file", "create_file", "download_file_content", "get_file_metadata", "get_file_permissions",
                "get_shared_drive_metadata", "list_file_revisions", "list_recent_files", "list_shared_drives", "read_file_content",
                "request_access", "resolve_comment_thread", "search_files", "share_file", "trash_file", "update_file",
                "upload_file_revision",
            ]),
        new(Google.Key, "calendar", "google-calendar", "Calendar", "The user's own Google Calendar: read, find times, and make and change events.",
            [Scope + "calendar.calendarlist.readonly", Scope + "calendar.events.freebusy", Scope + "calendar.events.readonly", Scope + "calendar.events"],
            [
                "create_event", "delete_event", "get_event", "list_calendars", "list_events", "respond_to_event", "search_events",
                "suggest_time", "update_event",
            ]),
        new(MicrosoftAccount.Key, "mail", "outlook", "Outlook", "The user's own Outlook mail: search and read it, draft, send, sort and trash it.",
            ["Mail.ReadWrite", "Mail.Send"],
            [
                "search_messages", "get_message", "create_draft", "send_message", "reply", "forward", "mark_message", "move_message",
                "trash_message",
            ]),
        new(MicrosoftAccount.Key, "calendar", "outlook-calendar", "Outlook Calendar", "The user's own Outlook calendar: read, make and change events, and answer invitations.",
            ["Calendars.ReadWrite"],
            ["list_events", "get_event", "create_event", "update_event", "delete_event", "respond_to_event"]),
        new(MicrosoftAccount.Key, "files", "onedrive", "OneDrive", "The user's own files in OneDrive: find, read and save them.",
            ["Files.ReadWrite"],
            ["search_files", "list_folder", "read_file", "save_file", "trash_file"]),
    ];

    public static AccountService? OfServer(string server) => All.FirstOrDefault(service => service.Server == server);

    /// <summary>The parts an account has.</summary>
    public static IEnumerable<AccountService> Of(string account) => All.Where(service => service.Account == account);

    /// <summary>Whether a sign-in with these rights holds those the part needs.</summary>
    public bool GrantedBy(string? scope)
    {
        // Microsoft names a right with or without its address before it.
        var held = (scope ?? "").Split(' ').Select(one => one.StartsWith(Graph, StringComparison.OrdinalIgnoreCase) ? one[Graph.Length..] : one);
        return Scopes.All(wanted => held.Contains(wanted, StringComparer.OrdinalIgnoreCase));
    }
}
