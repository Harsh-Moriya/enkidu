namespace Enkidu.Contracts;

/// <summary>Settings of <c>config.yaml</c> that are not of models or time.</summary>
/// <param name="DailyCapUsd">The most all task runs may spend in a local day, in dollars; null for no limit.</param>
/// <param name="ChatFolder">Where a chat works when its client names no folder and it is in no space; null for the standard one.</param>
/// <param name="StandardChatFolder">Where such a chat works while none is set.</param>
/// <param name="Port">The port the service listens on, set only on the server.</param>
/// <param name="ClaudePath">Where the claude program is, when the settings say; set only on the server.</param>
public sealed record ServiceSettings(
    double? DailyCapUsd, string? ChatFolder, string StandardChatFolder, int Port, string? ClaudePath);

/// <param name="Usd">More than nothing; null for no limit.</param>
public sealed record SetDailyCapRequest(double? Usd);

/// <param name="Path">The full path of a folder on the service's computer; null or empty for the standard one.</param>
public sealed record SetChatFolderRequest(string? Path);

public sealed record MemoryList(IReadOnlyList<MemoryFileInfo> Items);

/// <summary>A file of notes that goes into prompts.</summary>
/// <param name="Target"><c>user</c>, <c>instructions</c>, <c>learning</c>, <c>space</c> or <c>agent</c>.</param>
/// <param name="Space">The space of its memory, or of the agent whose it is; null outside one.</param>
/// <param name="Characters">How much it holds, a line break counted as one.</param>
public sealed record MemoryFileInfo(string Target, string? Space, string? Agent, int Characters);

/// <param name="Text">What the file holds, with its line breaks as \n.</param>
/// <param name="Limit">The most characters it may hold.</param>
public sealed record MemoryText(string Text, int Limit);

/// <param name="Text">What the file is to hold.</param>
/// <param name="Was">What it held when this was written, so that what was saved there since is not lost.</param>
public sealed record SetMemoryRequest(string Text, string Was);

/// <summary>What one policy file says of each tool, as <c>allow</c>, <c>ask</c> or <c>deny</c>.</summary>
public sealed record PermissionRules(IReadOnlyList<PermissionRule> Items);

/// <param name="Rule">This file's rule; null in a space's or an agent's file that says nothing of the tool.</param>
/// <param name="Everywhere">The rule the global file gives it. A deny there holds everywhere.</param>
public sealed record PermissionRule(string Tool, string? Rule, string Everywhere);

/// <param name="Rule"><c>allow</c>, <c>ask</c> or <c>deny</c>; null takes the tool's line out of the file.</param>
public sealed record SetPermissionRequest(string Tool, string? Rule);
