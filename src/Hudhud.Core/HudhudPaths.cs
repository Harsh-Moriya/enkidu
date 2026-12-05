namespace Hudhud.Core;

/// <summary>Where Hudhud keeps user files and secrets.</summary>
public sealed record HudhudPaths(string Home, string ConfigDirectory)
{
    public string ConfigFile => Path.Combine(Home, "config.yaml");

    public string StateDirectory => Path.Combine(Home, "state");

    public string DatabaseFile => Path.Combine(StateDirectory, "hudhud.db");

    public string SecretsFile => Path.Combine(ConfigDirectory, "secrets.env");

    public static HudhudPaths Resolve(Func<string, string?> environment) => new(
        ResolveDirectory(environment("HUDHUD_HOME"), Environment.SpecialFolder.UserProfile, ".hudhud"),
        ResolveDirectory(environment("HUDHUD_CONFIG_DIR"), Environment.SpecialFolder.ApplicationData, "hudhud"));

    private static string ResolveDirectory(string? overridden, Environment.SpecialFolder parent, string name) =>
        string.IsNullOrWhiteSpace(overridden)
            // DoNotVerify: on Linux a folder that does not exist yet would otherwise come back empty.
            ? Path.Combine(Environment.GetFolderPath(parent, Environment.SpecialFolderOption.DoNotVerify), name)
            : Path.GetFullPath(overridden);
}
