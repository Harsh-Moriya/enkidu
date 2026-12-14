namespace Enkidu.Contracts;

/// <summary>A knowledge document an agent can read.</summary>
/// <param name="Path">Where it is in the knowledge folder, without <c>.md</c>, as <c>career/cv</c>; what <c>read_knowledge</c> takes.</param>
/// <param name="Description">What it holds, on one line.</param>
/// <param name="Updated">The day it was last changed, as <c>yyyy-MM-dd</c>; empty when the file does not say.</param>
/// <param name="Size">How many characters its text holds.</param>
/// <param name="Oversized">Whether it is longer than a document written through Enkidu may be.</param>
/// <param name="Space">The space it belongs to; null for a document that works everywhere.</param>
public sealed record KnowledgeInfo(string Path, string Description, string Updated, int Size, bool Oversized, string? Space = null);

/// <summary>A knowledge file or folder that was left out, and why.</summary>
/// <param name="Path">Where it is in the knowledge folder, and <c>space:</c> before it for a space's.</param>
/// <param name="Reason">What is wrong with it.</param>
public sealed record KnowledgeProblem(string Path, string Reason);

public sealed record KnowledgeList(IReadOnlyList<KnowledgeInfo> Items, IReadOnlyList<KnowledgeProblem> Problems);

/// <summary>One document with its text.</summary>
/// <param name="Text">What follows the front matter.</param>
public sealed record KnowledgeText(KnowledgeInfo Info, string Text);

/// <summary>
/// What to write in a knowledge document. For a new one the description and the text are required. For a change, whatever
/// is null stays as it is, and <paramref name="To"/> moves the document and is given alone.
/// </summary>
/// <param name="Description">What it holds and when it matters, on one line.</param>
/// <param name="Text">All of its text, in place of the old.</param>
/// <param name="To">The path it is to be moved to, in the same knowledge.</param>
public sealed record KnowledgeChange(string? Description = null, string? Text = null, string? To = null);
