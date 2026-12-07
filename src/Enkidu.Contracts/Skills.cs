namespace Enkidu.Contracts;

/// <summary>A skill the model can load, and the user can run by name.</summary>
/// <param name="Name">The skill's folder name, which is what <c>/name</c> and <c>load_skill</c> take.</param>
/// <param name="Description">What it is for and when to use it, on one line.</param>
/// <param name="Space">The space it belongs to; null for a skill that works everywhere.</param>
public sealed record SkillInfo(string Name, string Description, string? Space = null);

/// <summary>A skill folder that was left out, and why.</summary>
/// <param name="Folder">The folder's name.</param>
/// <param name="Reason">What is wrong with its <c>SKILL.md</c>.</param>
public sealed record SkillProblem(string Folder, string Reason);

public sealed record SkillList(IReadOnlyList<SkillInfo> Items, IReadOnlyList<SkillProblem> Problems);
