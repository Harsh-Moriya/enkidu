namespace Enkidu.Contracts;

/// <summary>What the service knows of its Telegram bot.</summary>
/// <param name="Configured">Whether a bot token is set.</param>
/// <param name="Source">Where the token is, one of <see cref="KeySources"/>; null when none is set.</param>
/// <param name="Bot">The bot's user name, when it was reached.</param>
/// <param name="Paired">Whether a chat has been paired, and is the one the bot answers.</param>
/// <param name="Pairing">The code to send to the bot to pair a chat, while one is valid.</param>
/// <param name="Problem">Why the bot cannot be used or reached now, written for the user; null when it is working or off.</param>
public sealed record TelegramStatus(
    bool Configured, string? Source, string? Bot, bool Paired, TelegramPairing? Pairing, string? Problem);

/// <param name="Code">Six digits, which the user sends as <c>/pair &lt;code&gt;</c> to the bot from a private chat.</param>
/// <param name="ExpiresAt">When the code stops working.</param>
public sealed record TelegramPairing(string Code, DateTimeOffset ExpiresAt);

/// <param name="Token">The bot's token from BotFather.</param>
public sealed record SetTelegramTokenRequest(string? Token);
