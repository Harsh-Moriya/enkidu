using System.Globalization;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>The answers a question offers, numbered so that they can be chosen by typing.</summary>
internal static class NumberedOptions
{
    /// <summary>A line for each option, such as <c>1. Flight: about 1.5 hours</c>.</summary>
    public static IEnumerable<string> Lines(QuestionChoices? choices) =>
        (choices?.Options ?? []).Select((option, index) => $"{index + 1}. {option.Label}{(option.Detail is null ? "" : $": {option.Detail}")}");

    /// <summary>The answer that was typed: the options whose numbers it is, or the words as they are.</summary>
    public static string Answer(QuestionChoices? choices, string typed)
    {
        if (choices is null)
        {
            return typed;
        }

        var parts = typed.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
        var numbers = parts.Select(part => int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0).Distinct().ToArray();
        return numbers.Length == 0 || (numbers.Length > 1 && !choices.Several) || numbers.Any(number => number < 1 || number > choices.Options.Count)
            ? typed
            : QuestionChoices.Words(numbers.Order().Select(number => choices.Options[number - 1]));
    }
}
