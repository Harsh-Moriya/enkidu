namespace Enkidu.Cli.Live;

/// <summary>One thing the box can complete what is typed to.</summary>
/// <param name="Replacement">What the whole text of the box becomes when this is chosen.</param>
/// <param name="Label">What the list shows for it.</param>
/// <param name="Description">What it is, or does, on one line.</param>
internal sealed record Suggestion(string Replacement, string Label, string Description);
