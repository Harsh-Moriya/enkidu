using Enkidu.Core.Conversations;
using Enkidu.Core.Mcp;
using Enkidu.Core.Tools;

namespace Enkidu.Core;

public enum ToolRule
{
    /// <summary>The tool runs.</summary>
    Allow,

    /// <summary>The user is asked first.</summary>
    Ask,

    /// <summary>The tool never runs.</summary>
    Deny,
}

/// <param name="Rule">What may be done.</param>
/// <param name="File">The file that decided, as a path inside the home folder.</param>
public sealed record Ruling(ToolRule Rule, string File);

/// <summary>
/// What tools may do: <c>policies/default.yaml</c>, adjusted by a <c>policy.yaml</c> beside the space's
/// <c>SPACE.md</c> and one beside the agent's <c>AGENT.md</c>.
/// </summary>
public static class Policy
{
    /// <summary>
    /// The rule for a tool, as the files say now. A <c>deny</c> in <c>default.yaml</c> is final. Otherwise the space's
    /// and the agent's rules take its place, and the stricter of the two where both list the tool. A tool that no file
    /// lists is asked about, and so is every tool of a chat whose space or agent cannot be had. Work handed over gets no
    /// looser rule than whoever handed it over had.
    /// </summary>
    /// <param name="paths">Where the files are.</param>
    /// <param name="tool">The tool's name.</param>
    /// <param name="scope">Who is calling, and in which space; null for the lead agent in no space.</param>
    /// <param name="ownFiles">
    /// Whether the call is a task run changing a file in the files folder it works in. Nobody is there to ask, so the
    /// global file's <c>ask</c> gives way; what a space's or an agent's file says, and any <c>deny</c>, stands.
    /// </param>
    /// <param name="allowedUnlessListed">Whether the tool is allowed where no file lists it.</param>
    /// <exception cref="InvalidDataException">A file is not valid YAML, names an unknown setting or holds a bad rule.</exception>
    public static Ruling RuleFor(
        EnkiduPaths paths, string tool, TurnScope? scope = null, bool ownFiles = false, bool allowedUnlessListed = false)
    {
        scope ??= TurnScope.Lead;
        var everywhere = Read(paths.PolicyFile);
        var global = Said(
            paths, paths.PolicyFile,
            everywhere.TryGetValue(tool, out var listed) ? listed : allowedUnlessListed ? ToolRule.Allow : UnlistedRule(tool));
        string?[] files =
        [
            scope.Space is { } space ? paths.SpacePolicyFile(space.Name) : null,
            paths.AgentPolicyFile(scope.Agent.Name, scope.Agent.Space),
        ];
        // All are read, even under a global deny, so that a mistake in any of them shows at the first call.
        var layers = files.OfType<string>()
            .Select(file => (File: file, Rules: Read(file)))
            .Where(layer => layer.Rules.ContainsKey(tool))
            .Select(layer => Said(paths, layer.File, layer.Rules[tool]))
            .ToList();
        var decided = global.Rule == ToolRule.Deny || layers.Count == 0 ? global : layers.MaxBy(layer => layer.Rule)!;
        if (ownFiles && layers.Count == 0 && decided.Rule == ToolRule.Ask)
        {
            decided = decided with { Rule = ToolRule.Allow };
        }

        // The rules of what is missing may have forbidden this, so nothing runs without a yes.
        var own = scope.Incomplete && decided.Rule == ToolRule.Allow ? decided with { Rule = ToolRule.Ask } : decided;
        if (scope.Caller is not { } caller)
        {
            return own;
        }

        // Otherwise handing work over would be a way around the caller's rules.
        var theirs = RuleFor(paths, tool, caller, ownFiles, allowedUnlessListed);
        return theirs.Rule > own.Rule ? theirs : own;
    }

    /// <summary>The rules one file lists; none when it is not there.</summary>
    /// <exception cref="InvalidDataException">The file is not valid YAML, names an unknown setting or holds a bad rule.</exception>
    public static IReadOnlyDictionary<string, ToolRule> Listed(string file) => Read(file);

    /// <summary>What the global file's rules give a tool, listed there or not.</summary>
    public static ToolRule Everywhere(IReadOnlyDictionary<string, ToolRule> listed, string tool) =>
        listed.TryGetValue(tool, out var rule) ? rule : UnlistedRule(tool);

    /// <summary>A rule as the files write it.</summary>
    public static string Word(ToolRule rule) => rule.ToString().ToLowerInvariant();

    /// <summary>
    /// Sets or takes out the line of one tool in a policy file, leaving the rest as it was written. What is saved
    /// is read back, and the file is put back as it was if it does not say just that.
    /// </summary>
    /// <param name="file">The policy file, which is made if it is not there.</param>
    /// <param name="rule">The rule; null takes the line out.</param>
    /// <exception cref="InvalidDataException">The file cannot be read, or is written so that a line of it cannot be changed.</exception>
    public static void Save(string file, string tool, ToolRule? rule)
    {
        lock (Writing)
        {
            var expected = Read(file);
            if (rule is { } set)
            {
                expected[tool] = set;
            }
            else if (!expected.Remove(tool))
            {
                return;
            }

            var before = File.Exists(file) ? SharedFile.ReadAllText(file) : null;
            var newline = before?.Contains("\r\n", StringComparison.Ordinal) == true ? "\r\n" : "\n";
            OwnerOnlyFile.Write(
                file, EnkiduConfig.WithLine(before ?? "", "tools", tool, rule is { } written ? Word(written) : "", newline));
            if (Says(file, expected))
            {
                return;
            }

            if (before is null)
            {
                File.Delete(file);
            }
            else
            {
                OwnerOnlyFile.Write(file, before);
            }

            throw new InvalidDataException($"The app cannot change a file written as {file} is. Edit it on the server.");
        }
    }

    private static readonly Lock Writing = new();

    private static bool Says(string file, Dictionary<string, ToolRule> expected)
    {
        try
        {
            var read = Read(file);
            return read.Count == expected.Count && !read.Except(expected).Any();
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static Ruling Said(EnkiduPaths paths, string file, ToolRule rule) =>
        new(rule, Path.GetRelativePath(paths.Home, file).Replace('\\', '/'));

    private static Dictionary<string, ToolRule> Read(string file)
    {
        var listed = YamlFile.Read<Document>(file)?.Tools ?? [];
        // Every rule is checked, so that a mistake shows at the first call rather than when its tool comes up.
        return listed.ToDictionary(entry => entry.Key, entry => Parse(entry.Key, entry.Value, file));
    }

    // What the user's own skills do is theirs to decide, so loading one needs no yes unless the file says otherwise. Nor
    // does reading their knowledge, which changes nothing, or handing work to their own agents or starting a sub-agent,
    // as every call made there is judged in turn. A question to the user is its own asking, and so is a suggestion, which
    // changes nothing until the user answers it. The guide to Enkidu only says how it works.
    private static ToolRule UnlistedRule(string tool) =>
        tool is LoadSkillTool.Name or ReadKnowledgeTool.Name or DelegateTool.Name or SpawnTool.Name or UseServerTool.Name or AskUserTool.Name or SuggestTool.Name or ReadChatsTool.Name or AboutTool.Name or CheckTool.Name or CreateImageTool.Name or NotifyUserTool.Name
            ? ToolRule.Allow
            : ToolRule.Ask;

    private static ToolRule Parse(string tool, string? rule, string file) => rule switch
    {
        "allow" => ToolRule.Allow,
        "ask" => ToolRule.Ask,
        "deny" => ToolRule.Deny,
        _ => throw new InvalidDataException($"tools.{tool} in {file} must be allow, ask or deny, not \"{rule}\"."),
    };

    private sealed class Document
    {
        public Dictionary<string, string?>? Tools { get; set; }
    }
}
