namespace Enkidu.Core.Models;

/// <summary>A provider that is asked over the OpenAI chat completions API or the Messages API of Anthropic, and what is particular about it.</summary>
/// <param name="Name">What starts its model ids: <c>name:model</c>.</param>
/// <param name="Display">How messages call it.</param>
/// <param name="Address">Where its API is, unless the user points it elsewhere.</param>
/// <param name="KeyName">What its key is called in <c>secrets.env</c> and in the environment; null for a provider that needs none.</param>
/// <param name="OpenRouterExtensions">
/// OpenRouter's own additions to the API: reasoning asked for as an object, cache marks on Anthropic's models, the price of
/// a call in its usage, and usage sent without being asked for.
/// </param>
/// <param name="ReasoningEffort">Whether it takes the level of reasoning as <c>reasoning_effort</c>. Where it does not, a level is not sent.</param>
/// <param name="Untried">Whether Enkidu has not been tried against the real service, only against a stand-in.</param>
/// <param name="IdPrefix">What its list of models puts in front of each id, which a request must leave out.</param>
/// <param name="AnthropicApi">Whether it is asked over the Messages API of Anthropic, which is not the OpenAI one.</param>
public sealed record ProviderEntry(
    string Name,
    string Display,
    Uri Address,
    string? KeyName,
    bool OpenRouterExtensions = false,
    bool ReasoningEffort = false,
    bool Untried = true,
    string? IdPrefix = null,
    bool AnthropicApi = false)
{
    /// <summary>The environment variable that points the service at another server, a proxy or a stand-in. The key goes wherever it points.</summary>
    public string AddressVariable => $"ENKIDU_{Name.ToUpperInvariant()}_URL";
}

/// <summary>
/// Every provider that is asked over HTTP. What the app lets the user set, and which names a tool, a
/// shell or a log must never see, are read from here, so that a provider added to the table is covered at once.
/// </summary>
public static class ProviderTable
{
    /// <summary>Shorter than this, a value is not redacted from output (see <see cref="Secrets"/>), and no key is.</summary>
    public const int ShortestKey = 8;

    private const int LongestKey = 512;

    public const string OpenRouterName = "openrouter";

    public const string OpenRouterKeyName = "OPENROUTER_API_KEY";

    public const string AnthropicName = "anthropic";

    public static IReadOnlyList<ProviderEntry> All { get; } =
    [
        new(OpenRouterName, "OpenRouter", new("https://openrouter.ai/api/v1/"), OpenRouterKeyName, OpenRouterExtensions: true, Untried: false),
        new("openai", "OpenAI", new("https://api.openai.com/v1/"), "OPENAI_API_KEY", ReasoningEffort: true),
        new("gemini", "Gemini", new("https://generativelanguage.googleapis.com/v1beta/openai/"), "GEMINI_API_KEY", ReasoningEffort: true, IdPrefix: "models/"),
        new("mistral", "Mistral", new("https://api.mistral.ai/v1/"), "MISTRAL_API_KEY"),
        new("groq", "Groq", new("https://api.groq.com/openai/v1/"), "GROQ_API_KEY"),
        new("xai", "xAI", new("https://api.x.ai/v1/"), "XAI_API_KEY"),
        new("deepseek", "DeepSeek", new("https://api.deepseek.com/"), "DEEPSEEK_API_KEY"),
        new(AnthropicName, "Anthropic", new("https://api.anthropic.com/v1/"), "ANTHROPIC_API_KEY", AnthropicApi: true),
        // Ollama listens on this address unless told otherwise. By the name "localhost" Windows would try [::1] first, and
        // reach it only after 2 s.
        new("ollama", "Ollama", new("http://127.0.0.1:11434/v1/"), KeyName: null),
    ];

    public static ProviderEntry OpenRouter => All[0];

    /// <summary>The names the keys go by.</summary>
    public static IReadOnlyList<string> KeyNames { get; } = [.. All.Where(provider => provider.KeyName is not null).Select(provider => provider.KeyName!)];

    public static ProviderEntry? Find(string name) => All.FirstOrDefault(provider => provider.Name == name);

    public static bool IsKeyName(string name) => KeyNames.Contains(name);

    /// <summary>Whether the cost of a call is known to the program that sums them up: the provider says it, or it is worked out from a list price.</summary>
    public static bool KnowsPrice(string modelId) =>
        ModelRouter.TrySplit(modelId, out var provider, out var model)
        && (provider == ClaudeCodeModel.ProviderName
            || Find(provider) is { OpenRouterExtensions: true }
            || provider == AnthropicName && AnthropicPrices.Find(model) is not null);

    /// <summary>Why a value cannot be a key, or null when it can.</summary>
    public static string? KeyProblem(string key) => key switch
    {
        { Length: < ShortestKey } => $"A key is at least {ShortestKey} characters long.",
        { Length: > LongestKey } => $"A key is at most {LongestKey} characters long.",
        [var first, ..] when first is '"' or '\'' => "Write the key without quotes.",
        _ when !key.All(c => c is > ' ' and <= '~') => "A key has no spaces, line breaks or characters outside plain ASCII.",
        _ => null,
    };
}
