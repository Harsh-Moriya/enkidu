namespace Enkidu.Core;

/// <summary>The default model, the model for small jobs and the reasoning setting, which can be changed while the service runs.</summary>
public sealed class LiveModels(EnkiduPaths paths, EnkiduConfig config)
{
    private readonly Lock _saving = new();

    // Replaced whole when saved, so that a reader sees the settings as they were or as they are, and no mix.
    private volatile EnkiduConfig _now = config;

    /// <inheritdoc cref="EnkiduConfig.DefaultModel"/>
    public string Default => _now.DefaultModel;

    /// <inheritdoc cref="EnkiduConfig.CheapModel"/>
    public string Cheap => _now.CheapModel;

    /// <inheritdoc cref="EnkiduConfig.Reasoning"/>
    public string? Reasoning => _now.Reasoning;

    /// <inheritdoc cref="EnkiduConfig.SkipsReasoning"/>
    public bool SkipsReasoning(string modelId) => _now.SkipsReasoning(modelId);

    /// <summary>Writes the settings to <c>config.yaml</c> and uses them from now on. See <see cref="EnkiduConfig.SaveModels"/>.</summary>
    public void Save(string? defaultModel, string? cheapModel, string? reasoning)
    {
        lock (_saving)
        {
            var read = EnkiduConfig.SaveModels(paths, defaultModel, cheapModel, reasoning);
            _now = _now with { DefaultModel = read.DefaultModel, CheapModel = read.CheapModel, Reasoning = read.Reasoning };
        }
    }
}
