using System.Buffers.Text;
using System.Security.Cryptography;
using Enkidu.Core.Accounts;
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

    /// <summary>The token of the second bot, which only sends.</summary>
    public const string TelegramNotifyTokenName = "ENKIDU_TELEGRAM_NOTIFY_TOKEN";

    /// <summary>The pair of keys the web app's notifications are signed with, as <c>public.private</c>.</summary>
    public const string PushKeyName = "ENKIDU_PUSH_KEY";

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

    /// <summary>The keys notifications are signed with, in the form a browser takes them, making and saving a pair if there is none.</summary>
    public (string Public, string Private) GetOrCreatePushKeys()
    {
        // Two devices asking at once must be given the same pair.
        lock (WriteLock)
        {
            if (Find(PushKeyName)?.Split('.') is [var savedPublic, var savedPrivate])
            {
                return (savedPublic, savedPrivate);
            }

            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var made = key.ExportParameters(includePrivateParameters: true);
            var (publicKey, privateKey) = (Base64Url.EncodeToString([4, .. made.Q.X!, .. made.Q.Y!]), Base64Url.EncodeToString(made.D));
            Set(PushKeyName, $"{publicKey}.{privateKey}");
            return (publicKey, privateKey);
        }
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
        .. FileEntries().Select(entry => entry.Name).Append(ApiTokenName).Append(TelegramTokenName).Append(TelegramNotifyTokenName).Append(PushKeyName)
            .Concat(ProviderTable.KeyNames).Distinct(),
    ];

    /// <summary>The text with each secret value in it replaced, wherever the text came from.</summary>
    /// <remarks>
    /// Values on commented lines count too, as an old key left there is a secret still. The passwords of the
    /// <see cref="Vault"/> are replaced in each form a page or a server would give them.
    /// </remarks>
    public string Redact(string text)
    {
        var values = FileEntries().Select(entry => entry.Value)
            .Append(Find(ApiTokenName))
            .Append(Find(TelegramTokenName))
            .Append(Find(TelegramNotifyTokenName))
            .Append(Find(PushKeyName))
            .Concat(ProviderTable.KeyNames.Select(Find))
            .Concat(new AccountStore(paths).Values());
        foreach (var value in values)
        {
            // A very short value is no secret, and replacing it would garble ordinary text.
            if (value?.Trim('"', '\'') is { Length: >= ShortestSecret } secret)
            {
                text = text.Replace(secret, "[secret removed]", StringComparison.Ordinal);
            }
        }

        // The longest first, so that a password that begins another does not leave the rest of that one showing.
        var forms = new Vault(paths).Entries().SelectMany(entry => Vault.Forms(entry.Password)).OrderByDescending(form => form.Text.Length);
        foreach (var (form, comparison) in forms)
        {
            text = text.Replace(form, "[secret removed]", comparison);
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

    private void Write(string content) => OwnerOnlyFile.Write(paths.SecretsFile, content);
}
