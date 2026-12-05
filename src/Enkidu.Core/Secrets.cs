using System.Security.Cryptography;

namespace Enkidu.Core;

/// <summary>
/// Reads secrets from environment variables and <c>secrets.env</c> (<c>NAME=value</c> lines, <c>#</c> comments).
/// An environment variable wins over the file.
/// </summary>
public sealed class Secrets(EnkiduPaths paths, Func<string, string?> environment)
{
    public const string ApiTokenName = "ENKIDU_API_TOKEN";

    public string? Find(string name)
    {
        var value = environment(name);
        return string.IsNullOrWhiteSpace(value) ? FindInFile(name) : value.Trim();
    }

    /// <summary>
    /// The token as it is set now, so that a changed one applies to a running service.
    /// Stays <paramref name="last"/> while none can be read, such as when the file is being saved.
    /// </summary>
    public string CurrentApiToken(string last)
    {
        try
        {
            return Find(ApiTokenName) ?? last;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return last;
        }
    }

    /// <summary>Returns the token clients present to the service, creating and saving one if there is none.</summary>
    /// <remarks>Only one process may create the token at a time.</remarks>
    public string GetOrCreateApiToken()
    {
        if (Find(ApiTokenName) is { } existing)
        {
            return existing;
        }

        var token = RandomNumberGenerator.GetHexString(64, lowercase: true);
        Append(ApiTokenName, token);
        return token;
    }

    private string? FindInFile(string name)
    {
        if (!File.Exists(paths.SecretsFile))
        {
            return null;
        }

        string? found = null;
        foreach (var line in SharedFile.ReadAllText(paths.SecretsFile).Split('\n'))
        {
            var parts = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (parts.Length == 2 && parts[0] == name)
            {
                found = parts[1];
            }
        }

        return string.IsNullOrEmpty(found) ? null : found;
    }

    private void Append(string name, string value)
    {
        OwnerOnlyDirectory.Create(paths.ConfigDirectory);
        var content = File.Exists(paths.SecretsFile) ? File.ReadAllText(paths.SecretsFile) : "";
        if (content.Length > 0 && !content.EndsWith('\n'))
        {
            content += "\n";
        }

        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            // Set at creation, so the token is never readable by others, even briefly.
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        // Written beside the target and moved over it, so a reader never sees a partial file.
        var temporary = paths.SecretsFile + ".tmp";
        File.Delete(temporary);
        using (var writer = new StreamWriter(temporary, options))
        {
            writer.Write($"{content}{name}={value}\n");
        }

        File.Move(temporary, paths.SecretsFile, overwrite: true);
    }
}
