namespace Hudhud.Core;

public static class HomeBootstrap
{
    private static readonly string ConfigTemplate = $"""
        # Hudhud configuration. Remove the leading "# " to change a setting.
        #
        # service:
        #   port: {HudhudConfig.DefaultServicePort}

        """;

    private const string UserTemplate = """
        # About you

        """;

    private const string InstructionsTemplate = """
        # Instructions for every agent

        """;

    /// <summary>Creates whatever is missing from the home folder. Existing files are never rewritten.</summary>
    public static void Run(HudhudPaths paths)
    {
        OwnerOnlyDirectory.Create(paths.StateDirectory);
        CreateIfMissing(paths.ConfigFile, ConfigTemplate);
        CreateIfMissing(Path.Combine(paths.Home, "USER.md"), UserTemplate);
        CreateIfMissing(Path.Combine(paths.Home, "HUDHUD.md"), InstructionsTemplate);
    }

    private static void CreateIfMissing(string file, string content)
    {
        if (!File.Exists(file))
        {
            File.WriteAllText(file, content);
        }
    }
}
