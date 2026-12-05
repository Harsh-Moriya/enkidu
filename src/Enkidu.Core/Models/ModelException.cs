namespace Enkidu.Core.Models;

/// <summary>A reply that could not be had. The message is written by Enkidu and safe to log.</summary>
/// <param name="code">One of <see cref="Contracts.TurnErrorCodes"/>.</param>
/// <param name="message">What happened and, where possible, what to do about it.</param>
/// <param name="providerMessage">The provider's own explanation.</param>
/// <param name="innerException">The failure underneath, if any.</param>
public sealed class ModelException(string code, string message, string? providerMessage = null, Exception? innerException = null)
    : Exception(message, innerException)
{
    public string Code => code;

    /// <summary>Shown to the user who asked, but never logged, as it may quote what they said.</summary>
    public string? ProviderMessage => providerMessage;

    /// <summary>Whether asking again soon may work.</summary>
    internal bool IsTransient { get; init; }

    /// <summary>How long the provider asked to be left alone.</summary>
    internal TimeSpan? RetryAfter { get; init; }
}
