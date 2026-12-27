using Enkidu.Core.Files;
using Enkidu.Core.Tools;

namespace Enkidu.Service;

/// <summary>Gets a file to the user's phone, for <c>send_file</c>: to the web app, to Telegram, or to both.</summary>
/// <param name="sent">Where the copies that the web app serves are kept.</param>
/// <param name="app">Whether a device is signed in to the web app.</param>
/// <param name="telegram">The bot, once it is made.</param>
internal sealed class PhoneFiles(SentFiles sent, Func<bool> app, Func<TelegramBot?> telegram)
{
    /// <summary>Whether there is anywhere to send a file to.</summary>
    public bool Reachable => app() || Paired;

    private bool Paired => telegram()?.Status().Paired == true;

    public async Task<string> SendAsync(string fullPath, string? caption, Guid? conversationId, CancellationToken cancellationToken)
    {
        var name = Path.GetFileName(fullPath);
        string? copy = null;
        string? problem = null;
        if (conversationId is { } chat && app())
        {
            try
            {
                copy = await sent.KeepAsync(chat, fullPath, cancellationToken);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException && Paired)
            {
                problem = "The web app did not get it.";
            }
        }

        // With nowhere else to go, the bot says what is wrong.
        if (copy is null || Paired)
        {
            try
            {
                var bot = telegram() ?? throw new ToolException("No phone is paired with Enkidu, so the file cannot be sent.");
                await bot.SendFileAsync(fullPath, caption, cancellationToken);
            }
            catch (ToolException exception) when (copy is not null)
            {
                problem = exception.Message;
            }
        }

        var said = problem is null ? $"Sent {name} to the user's phone." : $"Sent {name} to the user's phone, in part. {problem}";
        return copy is null ? said : $"{said}\n{copy}";
    }
}
