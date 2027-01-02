namespace Enkidu.Core;

public static class HomeBootstrap
{
    private static readonly string ConfigTemplate = $"""
        # Enkidu configuration. Remove the leading "# " to change a setting.
        #
        # service:
        #   port: {EnkiduConfig.DefaultServicePort}
        #
        # model:
        #   default: {EnkiduConfig.BuiltInDefaultModel}
        #   cheap: {EnkiduConfig.BuiltInCheapModel}
        #   images: {EnkiduConfig.BuiltInImageModel}
        #   reasoning: off  # or default; applies to every model
        #
        # claude:
        #   path: /full/path/to/claude  # only when it is not found on its own
        #   models: [claude-fable-5-2]  # offered besides opus, sonnet and haiku
        #
        # timezone: Europe/London  # times are read and shown in it; else in this computer's
        #
        # sandbox:  # Linux with bubblewrap; a space's SPACE.md can say sandbox and sandbox_network
        #   mode: auto  # auto confines where it can, required refuses to run unconfined, off never confines
        #   network: false
        #   read_only: []  # more folders commands may read, such as /home/me/.nvm
        #   memory_mb: 2048
        #   processes: 512

        """;

    private const string PolicyTemplate = """
        # What each tool may do: allow (it runs), ask (it waits for your yes) or deny (it never runs).
        # A tool that is not listed here is asked about. Whatever this file says, reading a file outside
        # a chat's working folder is asked about too, and so is changing one there. So is reading the secrets
        # and changing anything in Enkidu's own folders, this file included (its files folders are not its own in that sense). A change applies from the next tool call.
        # A policy.yaml written like this one, beside a SPACE.md or an AGENT.md, takes the place of what this file
        # says for that space or agent. A deny here is final.
        tools:
          read_file: allow
          load_skill: allow
          about_enkidu: allow
          check_enkidu: allow
          read_knowledge: allow
          delegate: allow
          spawn: allow
          use_server: allow
          suggest: allow
          read_chats: allow
          memory: ask
          knowledge: ask
          web_search: allow
          write_file: ask
          edit_file: ask
          shell: ask
          web_fetch: ask
          send_file: allow
          create_image: allow
          notify_user: allow

        """;

    private const string UserTemplate = """
        # About you

        """;

    private const string LearningTemplate = """
        # What to learn

        """;

    private const string InstructionsTemplate = """
        # Instructions for every agent

        """;

    /// <summary>Creates whatever is missing from the home folder. Existing files are never rewritten.</summary>
    public static void Run(EnkiduPaths paths)
    {
        OwnerOnlyDirectory.Create(paths.StateDirectory);
        // The extensions folder is made before anything is in it, so that confined chats can be kept out of it. The config
        // folder is named first, as it holds the secrets and must not be made open to others on the way to the other.
        OwnerOnlyDirectory.Create(paths.ConfigDirectory);
        OwnerOnlyDirectory.Create(paths.ExtensionsDirectory);
        foreach (var (file, content) in Defaults(paths))
        {
            Create(file, content);
        }
    }

    /// <summary>Makes one of the files <see cref="Run"/> makes, if it is not there.</summary>
    internal static void Make(EnkiduPaths paths, string file) => Create(file, Default(paths, file)!);

    private static void Create(string file, string content)
    {
        if (!File.Exists(file))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, content);
        }
    }

    /// <summary>The files <see cref="Run"/> would make.</summary>
    internal static IEnumerable<string> Missing(EnkiduPaths paths) =>
        Defaults(paths).Select(entry => entry.File).Where(file => !File.Exists(file));

    /// <summary>What <see cref="Run"/> would write to a file; null when it makes no such file.</summary>
    internal static string? Default(EnkiduPaths paths, string file) =>
        Defaults(paths).FirstOrDefault(entry => entry.File == file).Content;

    private static (string File, string Content)[] Defaults(EnkiduPaths paths) =>
    [
        (paths.ConfigFile, ConfigTemplate),
        (paths.UserFile, UserTemplate),
        (paths.InstructionsFile, InstructionsTemplate),
        (paths.LearningFile, LearningTemplate),
        (paths.PolicyFile, PolicyTemplate),
        (paths.OrchestratorFile, Agents.AgentLibrary.OrchestratorTemplate()),
    ];
}
