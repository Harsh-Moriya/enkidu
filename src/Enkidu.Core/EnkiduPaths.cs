namespace Enkidu.Core;

/// <summary>Where Enkidu keeps user files and secrets.</summary>
public sealed record EnkiduPaths(string Home, string ConfigDirectory)
{
    public const string HomeVariable = "ENKIDU_HOME";

    public const string ConfigDirectoryVariable = "ENKIDU_CONFIG_DIR";

    public string ConfigFile => Path.Combine(Home, "config.yaml");

    /// <summary>Facts about the user.</summary>
    public string UserFile => Path.Combine(Home, "USER.md");

    /// <summary>The user's instructions to the assistant.</summary>
    public string InstructionsFile => Path.Combine(Home, "ENKIDU.md");

    /// <summary>One folder per skill, each holding a <c>SKILL.md</c>.</summary>
    public string SkillsDirectory => Path.Combine(Home, "skills");

    /// <summary>One folder per agent, each holding an <c>AGENT.md</c>.</summary>
    public string AgentsDirectory => Path.Combine(Home, "agents");

    /// <summary>What an agent has learned, in its own folder beside its <c>AGENT.md</c>.</summary>
    public string AgentMemoryFile(string agent) => Path.Combine(AgentsDirectory, agent, "MEMORY.md");

    /// <summary>The lead agent's file, written when the home folder is first made.</summary>
    public string OrchestratorFile => Path.Combine(AgentsDirectory, "enkidu", "AGENT.md");

    /// <summary>What tools may do without asking.</summary>
    public string PolicyFile => Path.Combine(Home, "policies", "default.yaml");

    public string StateDirectory => Path.Combine(Home, "state");

    public string DatabaseFile => Path.Combine(StateDirectory, "enkidu.db");

    public string LockFile => Path.Combine(StateDirectory, "service.lock");

    public string ServiceFile => Path.Combine(StateDirectory, "service.json");

    public string LogDirectory => Path.Combine(StateDirectory, "logs");

    /// <summary>Holds the whole of each tool output too long to be given to a model.</summary>
    public string ToolOutputDirectory => Path.Combine(StateDirectory, "tool-output");

    /// <summary>Holds the images sent with messages, one folder per conversation.</summary>
    public string AttachmentsDirectory => Path.Combine(StateDirectory, "attachments");

    public string SecretsFile => Path.Combine(ConfigDirectory, "secrets.env");

    public static EnkiduPaths Resolve(Func<string, string?> environment) => new(
        ResolveDirectory(environment(HomeVariable), Environment.SpecialFolder.UserProfile, ".enkidu"),
        ResolveDirectory(environment(ConfigDirectoryVariable), Environment.SpecialFolder.ApplicationData, "enkidu"));

    private static string ResolveDirectory(string? overridden, Environment.SpecialFolder parent, string name) =>
        string.IsNullOrWhiteSpace(overridden)
            // DoNotVerify: on Linux a folder that does not exist yet would otherwise come back empty.
            ? Path.Combine(Environment.GetFolderPath(parent, Environment.SpecialFolderOption.DoNotVerify), name)
            : Path.GetFullPath(overridden);
}
