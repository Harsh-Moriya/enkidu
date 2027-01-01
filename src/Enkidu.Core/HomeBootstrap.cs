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
        CreateIfMissing(paths.ConfigFile, ConfigTemplate);
        CreateIfMissing(paths.UserFile, UserTemplate);
        CreateIfMissing(paths.InstructionsFile, InstructionsTemplate);
        CreateIfMissing(paths.LearningFile, LearningTemplate);
        Directory.CreateDirectory(Path.GetDirectoryName(paths.PolicyFile)!);
        CreateIfMissing(paths.PolicyFile, PolicyTemplate);
        Directory.CreateDirectory(Path.GetDirectoryName(paths.OrchestratorFile)!);
        CreateIfMissing(paths.OrchestratorFile, Agents.AgentLibrary.OrchestratorTemplate());
    }

    private static void CreateIfMissing(string file, string content)
    {
        if (!File.Exists(file))
        {
            File.WriteAllText(file, content);
        }
    }
}
