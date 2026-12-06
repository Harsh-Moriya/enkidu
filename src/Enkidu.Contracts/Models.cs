namespace Enkidu.Contracts;

/// <summary>The levels of reasoning a chat can ask for, whichever provider serves the model.</summary>
public static class ReasoningLevels
{
    public const string Off = "off";

    public const string Low = "low";

    public const string Medium = "medium";

    public const string High = "high";

    public const string XHigh = "xhigh";

    public const string Max = "max";

    /// <summary>From least to most.</summary>
    public static readonly IReadOnlyList<string> All = [Off, Low, Medium, High, XHigh, Max];
}

/// <summary>What a model allows of reasoning.</summary>
/// <param name="Mandatory">The model always reasons, so <c>off</c> is not offered.</param>
/// <param name="Levels">The levels a chat may ask for, least first. Empty when the provider does not say, and then only the model's own default is available.</param>
/// <param name="DefaultLevel">What the model does when not asked; null when the provider does not say.</param>
public sealed record ReasoningSupport(bool Mandatory, IReadOnlyList<string> Levels, string? DefaultLevel);

/// <summary>A model a chat can use. Only models that can call tools are listed.</summary>
/// <param name="Id">The model as <c>provider:model</c>, as a chat and the configuration name it.</param>
/// <param name="Provider">The provider that serves it.</param>
/// <param name="Name">What the provider calls it.</param>
/// <param name="ContextLength">The most tokens it takes in one request; null when not said.</param>
/// <param name="PromptPrice">US dollars per million tokens sent; null when not said or not fixed.</param>
/// <param name="CompletionPrice">US dollars per million tokens written; null when not said or not fixed.</param>
/// <param name="Available">Whether the provider can be used now, which for OpenRouter means its key is set.</param>
/// <param name="AcceptsImages">Whether a message to it may carry images.</param>
public sealed record ModelInfo(
    string Id,
    string Provider,
    string Name,
    int? ContextLength,
    decimal? PromptPrice,
    decimal? CompletionPrice,
    ReasoningSupport Reasoning,
    bool Available,
    bool AcceptsImages = false);

/// <param name="DefaultModel">The model a chat uses when it has none of its own, as <c>provider:model</c>.</param>
public sealed record ModelList(IReadOnlyList<ModelInfo> Items, string DefaultModel);
