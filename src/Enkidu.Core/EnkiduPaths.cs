using Enkidu.Core.Tools;

namespace Enkidu.Core;

/// <summary>Where Enkidu keeps user files and secrets.</summary>
public sealed record EnkiduPaths(string Home, string ConfigDirectory)
{
    public const string HomeVariable = "ENKIDU_HOME";

    public const string ConfigDirectoryVariable = "ENKIDU_CONFIG_DIR";

    /// <summary>The home folder with links followed, which is the same however the folder was named.</summary>
    public string RealHome => FileReach.Real(Home);

    public string ConfigFile => Path.Combine(Home, "config.yaml");

    /// <summary>Facts about the user.</summary>
    public string UserFile => Path.Combine(Home, "USER.md");

    /// <summary>The user's instructions to the assistant.</summary>
    public string InstructionsFile => Path.Combine(Home, "ENKIDU.md");

    /// <summary>What the user wants Enkidu to notice and suggest, and what to leave alone; written by the user.</summary>
    public string LearningFile => Path.Combine(Home, "LEARNING.md");

    /// <summary>One folder per skill, each holding a <c>SKILL.md</c>.</summary>
    public string SkillsDirectory => Path.Combine(Home, "skills");

    /// <summary>One folder per agent, each holding an <c>AGENT.md</c>.</summary>
    public string AgentsDirectory => Path.Combine(Home, "agents");

    /// <summary>One file per task that works everywhere, <c>&lt;name&gt;.md</c>.</summary>
    public string TasksDirectory => Path.Combine(Home, "tasks");

    /// <summary>The tasks of a space, or those that work everywhere when <paramref name="space"/> is null.</summary>
    public string TasksDirectoryOf(string? space) => space is null ? TasksDirectory : Path.Combine(SpacesDirectory, space, "tasks");

    /// <summary>One folder per space, each holding a <c>SPACE.md</c> and the space's own skills and agents.</summary>
    public string SpacesDirectory => Path.Combine(Home, "spaces");

    /// <summary>One folder per custom tool, each holding a <c>TOOL.md</c> and the script it runs.</summary>
    public string ToolsDirectory => Path.Combine(Home, "tools");

    /// <summary>The custom tools of a space, or those that work everywhere when <paramref name="space"/> is null.</summary>
    public string ToolsDirectoryOf(string? space) => space is null ? ToolsDirectory : Path.Combine(SpacesDirectory, space, "tools");

    /// <summary>The MCP servers that work everywhere, one entry each in <c>mcp.yaml</c>.</summary>
    public string McpFile => Path.Combine(Home, "mcp.yaml");

    /// <summary>The <c>mcp.yaml</c> of a space, or the one that works everywhere when <paramref name="space"/> is null.</summary>
    public string McpFileOf(string? space) => space is null ? McpFile : Path.Combine(SpacesDirectory, space, "mcp.yaml");

    /// <summary>The skills of a space, or those that work everywhere when <paramref name="space"/> is null.</summary>
    public string SkillsDirectoryOf(string? space) => space is null ? SkillsDirectory : Path.Combine(SpacesDirectory, space, "skills");

    /// <summary>Topic folders of small documents, read on demand.</summary>
    public string KnowledgeDirectory => Path.Combine(Home, "knowledge");

    /// <summary>The knowledge of a space, or that which works everywhere when <paramref name="space"/> is null.</summary>
    public string KnowledgeDirectoryOf(string? space) => space is null ? KnowledgeDirectory : Path.Combine(SpacesDirectory, space, "knowledge");

    /// <summary>What agents make: one folder for everywhere, and one inside each space.</summary>
    public string FilesDirectory => Path.Combine(Home, "files");

    /// <summary>The files of a space, or those made everywhere when <paramref name="space"/> is null.</summary>
    public string FilesDirectoryOf(string? space) => space is null ? FilesDirectory : Path.Combine(SpacesDirectory, space, "files");

    /// <summary>Whether the path is in the folder of a server's own under <c>mcp</c>, the global one or a space's.</summary>
    public bool IsSavedByServer(string path) =>
        FileReach.WithReal([Home]).Any(home => Path.GetRelativePath(home, path).Split(Path.DirectorySeparatorChar)
            is ["mcp", _, _, ..] or ["spaces", _, "mcp", _, _, ..]);

    /// <summary>Whether the path is a files folder or inside one, as the home folder is found by its name or by where it leads.</summary>
    public bool IsInFiles(string path)
    {
        foreach (var home in FileReach.WithReal([Home]))
        {
            var parts = Path.GetRelativePath(home, path).Split(Path.DirectorySeparatorChar);
            if (parts is ["files", ..] or ["spaces", _, "files", ..])
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The agents of a space, or those that work everywhere when <paramref name="space"/> is null.</summary>
    public string AgentsDirectoryOf(string? space) => space is null ? AgentsDirectory : Path.Combine(SpacesDirectory, space, "agents");

    /// <summary>What an agent has learned, in its own folder beside its <c>AGENT.md</c>.</summary>
    public string AgentMemoryFile(string agent, string? space = null) => Path.Combine(AgentsDirectoryOf(space), agent, "MEMORY.md");

    /// <summary>What is known about a space, beside its <c>SPACE.md</c>.</summary>
    public string SpaceMemoryFile(string space) => Path.Combine(SpacesDirectory, space, "MEMORY.md");

    /// <summary>The lead agent's file, written when the home folder is first made.</summary>
    public string OrchestratorFile => Path.Combine(AgentsDirectory, "enkidu", "AGENT.md");

    /// <summary>What tools may do without asking.</summary>
    public string PolicyFile => Path.Combine(Home, "policies", "default.yaml");

    /// <summary>What tools may do in a space's chats, beside its <c>SPACE.md</c>.</summary>
    public string SpacePolicyFile(string space) => Path.Combine(SpacesDirectory, space, "policy.yaml");

    /// <summary>What tools may do for one agent, beside its <c>AGENT.md</c>.</summary>
    public string AgentPolicyFile(string agent, string? space = null) => Path.Combine(AgentsDirectoryOf(space), agent, "policy.yaml");

    /// <summary>
    /// Where a server's program starts when its entry names no folder. Not a files folder, which a task writes without
    /// asking: a program runs what it finds where it starts.
    /// </summary>
    public string McpDirectoryOf(string? space, string name) =>
        Path.Combine(space is null ? Home : Path.Combine(SpacesDirectory, space), "mcp", name);

    public string StateDirectory => Path.Combine(Home, "state");

    public string DatabaseFile => Path.Combine(StateDirectory, "enkidu.db");

    public string LockFile => Path.Combine(StateDirectory, "service.lock");

    public string ServiceFile => Path.Combine(StateDirectory, "service.json");

    public string LogDirectory => Path.Combine(StateDirectory, "logs");

    /// <summary>Holds the whole of each tool output too long to be given to a model.</summary>
    public string ToolOutputDirectory => Path.Combine(StateDirectory, "tool-output");

    /// <summary>Holds the images sent with messages, one folder per conversation.</summary>
    public string AttachmentsDirectory => Path.Combine(StateDirectory, "attachments");

    /// <summary>Holds the copies of the files sent to the user, which the web app serves.</summary>
    public string SentDirectory => Path.Combine(StateDirectory, "sent");

    /// <summary>A folder for each extension, which holds its library. Code the service runs, so it is kept where the keys are.</summary>
    public string ExtensionsDirectory => Path.Combine(ConfigDirectory, "extensions");

    public string ExtensionStateDirectory(string name) => Path.Combine(StateDirectory, "extensions", name);

    public string SecretsFile => Path.Combine(ConfigDirectory, "secrets.env");

    /// <summary>The sign-ins to other services, apart from the home folder as the secrets are.</summary>
    public string AccountsFile => Path.Combine(ConfigDirectory, "accounts.json");

    /// <summary>The sign-ins the user stored, apart from the home folder as the secrets are.</summary>
    public string VaultFile => Path.Combine(ConfigDirectory, "vault.yaml");

    /// <summary>There once <c>enkidu move</c> has taken this Enkidu elsewhere.</summary>
    public string MovedFile => Path.Combine(ConfigDirectory, "moved");

    public static EnkiduPaths Resolve(Func<string, string?> environment) => new(
        ResolveDirectory(environment(HomeVariable), Environment.SpecialFolder.UserProfile, ".enkidu"),
        ResolveDirectory(environment(ConfigDirectoryVariable), Environment.SpecialFolder.ApplicationData, "enkidu"));

    private static string ResolveDirectory(string? overridden, Environment.SpecialFolder parent, string name) =>
        string.IsNullOrWhiteSpace(overridden)
            // DoNotVerify: on Linux a folder that does not exist yet would otherwise come back empty.
            ? Path.Combine(Environment.GetFolderPath(parent, Environment.SpecialFolderOption.DoNotVerify), name)
            : Path.GetFullPath(overridden);
}
