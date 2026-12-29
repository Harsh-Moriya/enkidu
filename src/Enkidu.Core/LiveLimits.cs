namespace Enkidu.Core;

/// <summary>The daily limit on task runs and the folder of chats that name none, which can be changed while the service runs.</summary>
public sealed class LiveLimits(EnkiduPaths paths, EnkiduConfig config)
{
    private readonly Lock _saving = new();

    // Replaced whole when saved, so that a reader sees the settings as they were or as they are, and no mix.
    private volatile EnkiduConfig _now = config;

    /// <inheritdoc cref="EnkiduConfig.DailyCapUsd"/>
    public double? DailyCapUsd => _now.DailyCapUsd;

    /// <inheritdoc cref="EnkiduConfig.ChatFolder"/>
    public string? ChatFolder => _now.ChatFolder;

    /// <inheritdoc cref="EnkiduConfig.SaveDailyCap"/>
    public void SaveDailyCap(double? usd)
    {
        lock (_saving)
        {
            _now = _now with { DailyCapUsd = EnkiduConfig.SaveDailyCap(paths, usd).DailyCapUsd };
        }
    }

    /// <inheritdoc cref="EnkiduConfig.SaveChatFolder"/>
    public void SaveChatFolder(string? folder)
    {
        lock (_saving)
        {
            _now = _now with { ChatFolder = EnkiduConfig.SaveChatFolder(paths, folder).ChatFolder };
        }
    }
}
