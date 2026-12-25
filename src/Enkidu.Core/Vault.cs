using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Enkidu.Core.Models;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Enkidu.Core;

/// <param name="Name">What the entry is called.</param>
/// <param name="Site">The only address the password is for: scheme, host and port, as <c>https://github.com</c>.</param>
/// <param name="Username">Who signs in. Not a secret.</param>
/// <param name="Password">Never given to a model, returned by the service or logged.</param>
public sealed record VaultEntry(string Name, string Site, string Username, string Password);

/// <summary>
/// The sign-ins the user stored, in <c>vault.yaml</c> beside <c>secrets.env</c>: apart from the home folder, so that no
/// backup holds them and no confined program sees them.
/// </summary>
public sealed class Vault(EnkiduPaths paths)
{
    private const int LongestUsername = 320;

    private const int LongestPassword = 1000;

    private static readonly Lock WriteLock = new();

    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The entries, by name. None when there is no file.</summary>
    /// <exception cref="InvalidDataException">The file is not as Enkidu writes it.</exception>
    public IReadOnlyList<VaultEntry> Entries() =>
        [.. Read().OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => new VaultEntry(entry.Key, entry.Value.Site!, entry.Value.Username!, entry.Value.Password!))];

    /// <summary>Stores an entry, in the place of any of the same name, and says how it was kept.</summary>
    /// <exception cref="ArgumentException">A part of it will not do; the words are for the user and never hold the password.</exception>
    public VaultEntry Set(string name, string site, string username, string password)
    {
        if (!FrontMatter.IsName(name))
        {
            throw new ArgumentException("A name is lowercase letters, digits and single hyphens, up to 64 characters.");
        }

        var origin = OriginOf(site) ?? throw new ArgumentException(
            "The site is an address beginning with https://, such as https://github.com. http:// will do only for this computer.");
        var who = username.Trim();
        if (who.Length is 0 or > LongestUsername || who.Any(char.IsControl))
        {
            throw new ArgumentException($"A username is one line of up to {LongestUsername} characters.");
        }

        // A shorter one could not be blanked without garbling ordinary words.
        if (password.Length is < ProviderTable.ShortestKey or > LongestPassword || password.Any(char.IsControl))
        {
            throw new ArgumentException($"A password is one line of {ProviderTable.ShortestKey} to {LongestPassword} characters.");
        }

        lock (WriteLock)
        {
            var entries = Read();
            entries[name] = new Stored { Site = origin, Username = who, Password = password };
            Write(entries);
        }

        return new VaultEntry(name, origin, who, password);
    }

    /// <summary>Takes an entry out, and says whether there was one.</summary>
    public bool Remove(string name)
    {
        lock (WriteLock)
        {
            var entries = Read();
            if (!entries.Remove(name))
            {
                return false;
            }

            Write(entries);
            return true;
        }
    }

    /// <summary>
    /// Each way a password may be written by a page or a server that was given it: as it is, in an address or a posted
    /// form, between the quotes of JSON, YAML or JavaScript, and as a page snapshot shows it.
    /// </summary>
    internal static IEnumerable<(string Text, StringComparison Comparison)> Forms(string password)
    {
        // A snapshot drops zero-width spaces and soft hyphens, makes one space of a run and trims the ends.
        var shown = Regex.Replace(password.Replace("\u200b", "", StringComparison.Ordinal).Replace("\u00ad", "", StringComparison.Ordinal), @"\s+", " ").Trim();
        // What is left of one made mostly of spaces is too short to blank.
        return shown != password && shown.Length >= ProviderTable.ShortestKey ? [.. Written(password), .. Written(shown)] : Written(password);
    }

    private static IEnumerable<(string Text, StringComparison Comparison)> Written(string password)
    {
        yield return (password, StringComparison.Ordinal);
        // The hex digits of an encoded character come in either case.
        yield return (Encoded(password, "-._~", spaceAsPlus: false), StringComparison.OrdinalIgnoreCase);
        yield return (Encoded(password, "*-._", spaceAsPlus: true), StringComparison.OrdinalIgnoreCase);
        yield return (Encoded(password, "-_.!~*'()", spaceAsPlus: false), StringComparison.OrdinalIgnoreCase);
        yield return (JsonSerializer.Serialize(password, Relaxed)[1..^1], StringComparison.Ordinal);
        yield return (JsonSerializer.Serialize(password)[1..^1], StringComparison.Ordinal);
        // The code that types it holds it as JSON, and a server that records its calls writes that code as JSON again.
        yield return (JsonSerializer.Serialize(JsonSerializer.Serialize(password)[1..^1], Relaxed)[1..^1], StringComparison.Ordinal);
        yield return (password.Replace("'", "''", StringComparison.Ordinal), StringComparison.Ordinal);
        var json = JsonSerializer.Serialize(password, Relaxed)[1..^1];
        yield return (json.Replace("\\\"", "\"", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    private static string Encoded(string text, string kept, bool spaceAsPlus)
    {
        var encoded = new StringBuilder();
        foreach (var value in Encoding.UTF8.GetBytes(text))
        {
            if (char.IsAsciiLetterOrDigit((char)value) || kept.Contains((char)value))
            {
                encoded.Append((char)value);
            }
            else if (value == ' ' && spaceAsPlus)
            {
                encoded.Append('+');
            }
            else
            {
                encoded.Append('%').Append(value.ToString("X2"));
            }
        }

        return encoded.ToString();
    }

    // The scheme, host and port of a secure address, as a browser writes them; null when it is not one.
    private static string? OriginOf(string site)
    {
        if (!Uri.TryCreate(site.Trim(), UriKind.Absolute, out var address)
            || address.UserInfo.Length > 0
            || address.Host.Length == 0
            || !(address.Scheme == Uri.UriSchemeHttps || (address.Scheme == Uri.UriSchemeHttp && address.IsLoopback)))
        {
            return null;
        }

        var host = address.HostNameType == UriHostNameType.Dns ? address.IdnHost.ToLowerInvariant() : address.Host;
        return $"{address.Scheme}://{host}{(address.IsDefaultPort ? "" : $":{address.Port}")}";
    }

    private Dictionary<string, Stored> Read()
    {
        var entries = YamlFile.Read<Document>(paths.VaultFile)?.Entries ?? [];
        if (entries.Values.Any(entry => entry is not { Site: not null, Username: not null, Password: not null }))
        {
            throw new InvalidDataException($"Cannot read {paths.VaultFile}: an entry has no site, username or password.");
        }

        return entries!;
    }

    private void Write(Dictionary<string, Stored> entries)
    {
        var serializer = new SerializerBuilder().WithNamingConvention(UnderscoredNamingConvention.Instance).Build();
        OwnerOnlyFile.Write(paths.VaultFile, serializer.Serialize(new Document { Entries = entries! }));
    }

    private sealed class Document
    {
        public Dictionary<string, Stored?>? Entries { get; set; }
    }

    private sealed class Stored
    {
        public string? Site { get; set; }

        public string? Username { get; set; }

        public string? Password { get; set; }
    }
}
