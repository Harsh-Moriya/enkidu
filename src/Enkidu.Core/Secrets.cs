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

    public const string TelegramTokenName = "ENKIDU_TELEGRAM_TOKEN";

    private const int ShortestSecret = ProviderTable.ShortestKey;

    private static readonly Lock WriteLock = new();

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

    /// <summary>Whether an environment variable holds the secret, which then wins over any line of the file.</summary>
    public bool IsFromEnvironment(string name) => !string.IsNullOrWhiteSpace(environment(name));

    /// <summary>
    /// Stores a secret: the line that holds it is replaced, or one is added. Every other line stays as it is.
    /// </summary>
    /// <remarks>The caller has checked the name and the value, as neither may hold a line break.</remarks>
    public void Set(string name, string value) => Edit(name, value);

    /// <summary>Takes every line that holds the secret out of the file, and says whether there was one.</summary>
    public bool Remove(string name) => Edit(name, null);

    /// <summary>The names under which secrets may be found in the environment of a program.</summary>
    public IReadOnlyList<string> Names() =>
    [
        .. FileEntries().Select(entry => entry.Name).Append(ApiTokenName).Append(TelegramTokenName).Concat(ProviderTable.KeyNames).Distinct(),
    ];

    /// <summary>The text with each secret value in it replaced, wherever the text came from.</summary>
    /// <remarks>Values on commented lines count too, as an old key left there is a secret still.</remarks>
    public string Redact(string text)
    {
        var values = FileEntries().Select(entry => entry.Value)
            .Append(Find(ApiTokenName))
            .Append(Find(TelegramTokenName))
            .Concat(ProviderTable.KeyNames.Select(Find));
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
            if (ParseLine(line) is { } entry)
            {
                yield return entry;
            }
        }
    }

    private static (string Name, string Value)? ParseLine(string line) =>
        line.Split('=', 2, StringSplitOptions.TrimEntries) is [var name, var value] ? (name, value) : null;

    // Serialized, as two replacements at once would each start from the file as it was and one would be lost.
    private bool Edit(string name, string? value)
    {
        lock (WriteLock)
        {
            var content = File.Exists(paths.SecretsFile) ? SharedFile.ReadAllText(paths.SecretsFile) : "";
            var lineBreak = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var lines = content.Split('\n').Select(line => line.TrimEnd('\r')).ToList();
            if (lines[^1].Length == 0)
            {
                lines.RemoveAt(lines.Count - 1);
            }

            var found = false;
            var kept = new List<string>();
            foreach (var line in lines)
            {
                if (ParseLine(line) is not { } entry || entry.Name != name)
                {
                    kept.Add(line);
                    continue;
                }

                // The first line that held it takes the new value and any more are dropped, so that no old value stays behind.
                if (!found && value is not null)
                {
                    kept.Add($"{name}={value}");
                }

                found = true;
            }

            if (!found && value is null)
            {
                return false;
            }

            if (!found)
            {
                kept.Add($"{name}={value}");
            }

            Write(kept.Count == 0 ? "" : string.Join(lineBreak, kept) + lineBreak);
            return found;
        }
    }

    private void Append(string name, string value)
    {
        var content = File.Exists(paths.SecretsFile) ? File.ReadAllText(paths.SecretsFile) : "";
        if (content.Length > 0 && !content.EndsWith('\n'))
        {
            content += "\n";
        }

        Write($"{content}{name}={value}\n");
    }

    private void Write(string content)
    {
        OwnerOnlyDirectory.Create(paths.ConfigDirectory);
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
            writer.Write(content);
        }

        try
        {
            File.Move(temporary, paths.SecretsFile, overwrite: true);
        }
        // A copy of every secret is not left lying beside the file because something held it open.
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }
}
