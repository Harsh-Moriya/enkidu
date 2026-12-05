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

/// <summary>What <c>policies/default.yaml</c> says tools may do.</summary>
public static class Policy
{
    /// <summary>The rule for a tool, as the file says now. A tool it does not list is asked about.</summary>
    /// <exception cref="InvalidDataException">The file is not valid YAML, names an unknown setting or holds a bad rule.</exception>
    public static ToolRule RuleFor(EnkiduPaths paths, string tool)
    {
        var listed = YamlFile.Read<Document>(paths.PolicyFile)?.Tools ?? [];
        // Every rule is checked, so that a mistake shows at the first call rather than when its tool comes up.
        var rules = listed.ToDictionary(entry => entry.Key, entry => Parse(entry.Key, entry.Value, paths.PolicyFile));
        return rules.GetValueOrDefault(tool, ToolRule.Ask);
    }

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
