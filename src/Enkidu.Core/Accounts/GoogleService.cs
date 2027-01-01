namespace Enkidu.Core.Accounts;

/// <summary>A part of a Google account, which Google serves as an MCP server of its own.</summary>
/// <param name="Id">The part of the account, as the switch for it is named.</param>
/// <param name="Server">What the model calls its server.</param>
/// <param name="Title">What the user reads.</param>
/// <param name="Description">What the model is told the server is for.</param>
/// <param name="Scopes">The rights it is signed in with.</param>
/// <param name="Tools">
/// Its tools as Google documents them. These are not asked about by Enkidu, as Google asks before one of them sends,
/// shares or trashes; a tool that is not listed here is asked about like any other server's.
/// </param>
public sealed record GoogleService(
    string Id, string Server, string Title, string Description, IReadOnlyList<string> Scopes, IReadOnlyList<string> Tools)
{
    private const string Scope = "https://www.googleapis.com/auth/";

    public static IReadOnlyList<GoogleService> All { get; } =
    [
        new("gmail", "gmail", "Gmail", "The user's own Gmail: search and read mail, draft, send, label and trash it.",
            [Scope + "gmail.readonly", Scope + "gmail.compose", Scope + "gmail.modify"],
            [
                "apply_sensitive_message_label", "apply_sensitive_thread_label", "create_draft", "create_label", "forward", "get_draft",
                "get_message", "get_thread", "label_message", "label_thread", "list_drafts", "list_filters", "list_labels",
                "mark_message_spam", "mark_thread_spam", "reply", "search_threads", "send_message", "trash_message", "trash_thread",
                "unlabel_message", "unlabel_thread", "unmark_message_spam", "unmark_thread_spam", "untrash_message", "untrash_thread",
                "update_draft", "update_label", "update_message_labels",
            ]),
        new("drive", "google-drive", "Drive", "The user's own Google Drive: search, read, make and share files.",
            [Scope + "drive.readonly", Scope + "drive.file"],
            [
                "add_comment_reply", "copy_file", "create_file", "download_file_content", "get_file_metadata", "get_file_permissions",
                "get_shared_drive_metadata", "list_file_revisions", "list_recent_files", "list_shared_drives", "read_file_content",
                "request_access", "resolve_comment_thread", "search_files", "share_file", "trash_file", "update_file",
                "upload_file_revision",
            ]),
        new("calendar", "google-calendar", "Calendar", "The user's own Google Calendar: read, find times, and make and change events.",
            [Scope + "calendar.calendarlist.readonly", Scope + "calendar.events.freebusy", Scope + "calendar.events.readonly", Scope + "calendar.events"],
            [
                "create_event", "delete_event", "get_event", "list_calendars", "list_events", "respond_to_event", "search_events",
                "suggest_time", "update_event",
            ]),
    ];

    public static GoogleService? OfServer(string server) => All.FirstOrDefault(service => service.Server == server);
}
