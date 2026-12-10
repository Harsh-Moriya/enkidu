using System.Security.Cryptography;
using Enkidu.Core.Models;

namespace Enkidu.Core;

/// <summary>
/// Reads secrets from environment variables and <c>secrets.env</c> (<c>NAME=value</c> lines, <c>#</c> comments).
/// An environment variable wins over the file.
/// </summary>
public sealed class Secrets(EnkiduPaths paths, Func<string, string?> environment)
{
    public const string ApiTokenName = "ENKIDU_API_TOKEN";

    private const int ShortestSecret = 8;

    public string? Find(string name)
    {
        var value = environment(name);
        return string.IsNullOrWhiteSpace(value) ? FindInFile(name) : value.Trim();
    }

    /// <summary>
    /// The value a line of <c>secrets.env</c> gives the name, for a program the user named it for. Only the file counts, as
    /// its values are the ones <see cref="Redact"/> knows.
    /// </summary>
    public string? FromFile(string name) => FindInFile(name);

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

    /// <summary>The names under which secrets may be found in the environment of a program.</summary>
    public IReadOnlyList<string> Names() =>
    [
        .. FileEntries().Select(entry => entry.Name).Append(ApiTokenName).Append(OpenRouterModel.KeyName).Distinct(),
    ];

    /// <summary>The text with each secret value in it replaced, wherever the text came from.</summary>
    /// <remarks>Values on commented lines count too, as an old key left there is a secret still.</remarks>
    public string Redact(string text)
    {
        var values = FileEntries().Select(entry => entry.Value)
            .Append(Find(ApiTokenName))
            .Append(Find(OpenRouterModel.KeyName));
        foreach (var value in values)
        {
            // A very short value is no secret, and replacing it would garble ordinary text.
            if (value?.Trim('"', '\'') is { Length: >= ShortestSecret } secret)
            {
                text = text.Replace(secret, "[secret removed]", StringComparison.Ordinal);
            }
        }

        return text;
    }

    private string? FindInFile(string name)
    {
        var found = FileEntries().LastOrDefault(entry => entry.Name == name).Value;
        return string.IsNullOrEmpty(found) ? null : found;
    }

    private IEnumerable<(string Name, string Value)> FileEntries()
    {
        if (!File.Exists(paths.SecretsFile))
        {
            yield break;
        }

        foreach (var line in SharedFile.ReadAllText(paths.SecretsFile).Split('\n'))
        {
            var parts = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (parts.Length == 2)
            {
                yield return (parts[0], parts[1]);
            }
        }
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
