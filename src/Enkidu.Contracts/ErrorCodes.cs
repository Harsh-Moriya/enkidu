namespace Enkidu.Contracts;

/// <summary>Values of the <c>code</c> field in the API's problem details responses.</summary>
public static class ErrorCodes
{
    public const string Unauthorized = "unauthorized";

    public const string NotFound = "not_found";

    public const string ConversationNotFound = "conversation_not_found";

    public const string TurnNotFound = "turn_not_found";

    /// <summary>The conversation has no such image, or its file is gone.</summary>
    public const string ImageNotFound = "image_not_found";

    public const string ApprovalNotFound = "approval_not_found";

    /// <summary>The approval was already answered, or its turn is over.</summary>
    public const string ApprovalResolved = "approval_resolved";

    /// <summary>The conversation has a turn that is waiting or running.</summary>
    public const string ConversationBusy = "conversation_busy";

    /// <summary>The list of models could not be had from the provider that holds it.</summary>
    public const string ModelsUnavailable = "models_unavailable";

    /// <summary>The earlier messages could not be summarized by the model that does it.</summary>
    public const string CompactionFailed = "compaction_failed";

    /// <summary>What was to be created, or renamed to, is there already.</summary>
    public const string AlreadyExists = "already_exists";

    /// <summary>A folder to install changed after it was shown.</summary>
    public const string DraftChanged = "draft_changed";

    /// <summary>The provider's key comes from an environment variable of the service, which the app cannot change.</summary>
    public const string KeyFromEnvironment = "key_from_environment";

    /// <summary>The Telegram bot could not be reached with the token.</summary>
    public const string TelegramUnavailable = "telegram_unavailable";

    /// <summary>The web app asked for what takes the device's passkey again, and it was not used a short while ago.</summary>
    public const string PasskeyNeeded = "passkey_needed";

    /// <summary>The device has a passphrase and no passkey, so it confirms with that.</summary>
    public const string PassphraseNeeded = "passphrase_needed";

    public const string MethodNotAllowed = "method_not_allowed";

    public const string InvalidRequest = "invalid_request";

    /// <summary>A memory file was changed since the text to be saved was read from it.</summary>
    public const string MemoryChanged = "memory_changed";

    /// <summary>A change cannot be taken back, because what it changed has changed since or is gone.</summary>
    public const string UndoRefused = "undo_refused";

    /// <summary>A suggestion was answered when what it would do had changed since the user saw it; the problem holds what it does now.</summary>
    public const string SuggestionChanged = "suggestion_changed";

    /// <summary>A suggestion that was already approved or rejected was answered again.</summary>
    public const string SuggestionDecided = "suggestion_decided";

    public const string InternalError = "internal_error";
}
