using Enkidu.Contracts;
using Enkidu.Core.Agents;
using Enkidu.Core.Changes;
using Enkidu.Core.Spaces;

namespace Enkidu.Core.Tools;

/// <summary>A file of notes that goes into prompts.</summary>
/// <param name="Target"><c>user</c>, <c>instructions</c>, <c>learning</c>, <c>space</c> or <c>agent</c>.</param>
/// <param name="Space">The space of its memory, or of the agent whose it is; null outside one.</param>
/// <param name="Limit">Most characters it may hold, since all of it goes into prompts.</param>
/// <param name="Whose">What it is, as a change to it is named.</param>
public sealed record MemoryFile(string Target, string? Space, string? Agent, string Path, int Limit, string Whose);

public enum MemoryWrite
{
    Saved,

    /// <summary>The file no longer holds what the writer read.</summary>
    Changed,

    TooLong,
}

/// <summary>The files of notes as the user reads and writes them whole. Every write is a change that can be undone.</summary>
public sealed class MemoryFiles(EnkiduPaths paths, ChangeLog log)
{
    // The files the user alone writes may be longer than what agents add to a line at a time.
    private const int LargestGuidance = 20_000;

    public IReadOnlyList<MemoryFile> All() =>
    [
        new("user", null, null, paths.UserFile, MemoryTool.LargestFile, "what is known about the user, in USER.md"),
        new("instructions", null, null, paths.InstructionsFile, LargestGuidance, "the instructions for every agent, in ENKIDU.md"),
        new("learning", null, null, paths.LearningFile, LargestGuidance, "what to learn, in LEARNING.md"),
        .. SpaceLibrary.Scan(paths).Spaces.Select(space => new MemoryFile(
            "space", space.Name, null, paths.SpaceMemoryFile(space.Name), MemoryTool.LargestFile, $"the memory of the space {space.Name}")),
        .. AgentLibrary.ScanAll(paths).Agents.Select(agent => new MemoryFile(
            "agent", agent.Space, agent.Name, paths.AgentMemoryFile(agent.Name, agent.Space), MemoryTool.LargestFile, $"the memory of the agent {agent.Name}")),
    ];

    /// <summary>The one of <see cref="All"/> asked for; only a file that is listed is ever read or written.</summary>
    public MemoryFile? Find(string? target, string? space, string? agent) =>
        All().FirstOrDefault(file => file.Target == target && file.Space == space && file.Agent == agent);

    /// <summary>What a file holds, with its line breaks as \n; nothing when it is not there.</summary>
    public static string Read(MemoryFile file) => Raw(file).ReplaceLineEndings("\n");

    /// <summary>Puts <paramref name="text"/> in place of what the file holds, if it still holds <paramref name="was"/>.</summary>
    public MemoryWrite Write(MemoryFile file, string text, string was)
    {
        var after = text.ReplaceLineEndings("\n");
        if (after.Length > 0 && !after.EndsWith('\n'))
        {
            after += "\n";
        }

        var before = Read(file);
        if (before != was.ReplaceLineEndings("\n"))
        {
            return MemoryWrite.Changed;
        }

        if (after == before)
        {
            return MemoryWrite.Saved;
        }

        // A file already longer, written by hand, may still be saved shorter.
        if (after.Length > file.Limit && after.Length > before.Length)
        {
            return MemoryWrite.TooLong;
        }

        var result = MemoryWrite.Saved;
        try
        {
            log.Make(() => Planned(file, before, after), new ChangeOrigin());
        }
        catch (ChangedMeanwhileException)
        {
            result = MemoryWrite.Changed;
        }

        return result;
    }

    private static string Raw(MemoryFile file) => File.Exists(file.Path) ? SharedFile.ReadAllText(file.Path) : "";

    // Worked out in the log's lock, so that nothing an agent saves in between is lost.
    private HomeChange Planned(MemoryFile file, string before, string after)
    {
        var raw = Raw(file);
        if (raw.ReplaceLineEndings("\n") != before)
        {
            throw new ChangedMeanwhileException();
        }

        var written = raw.Contains("\r\n", StringComparison.Ordinal) ? after.Replace("\n", "\r\n") : after;
        var relative = System.IO.Path.GetRelativePath(paths.Home, file.Path).Replace('\\', '/');
        return new HomeChange(
            ChangeKinds.Memory, log.SpaceIdOf(file.Space), $"Change {file.Whose}", "",
            new ChangeDetail([], [new FileEdit(relative, File.Exists(file.Path) ? raw : null, written)]));
    }

    private sealed class ChangedMeanwhileException : Exception;
}
