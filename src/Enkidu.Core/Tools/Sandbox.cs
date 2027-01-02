using System.Diagnostics;
using Enkidu.Core.Conversations;

namespace Enkidu.Core.Tools;

/// <summary>Whether programs run for the model are confined. The order matters: a higher value is stricter.</summary>
public enum SandboxMode
{
    /// <summary>Never confined.</summary>
    Off,

    /// <summary>Confined where the computer can do it, and run as they are elsewhere.</summary>
    Auto,

    /// <summary>Confined, or not run at all.</summary>
    Required,
}

/// <summary>The words the files use for <see cref="SandboxMode"/>.</summary>
public static class SandboxModes
{
    public const string Names = "auto, required or off";

    /// <summary>The mode a word names; null for no word or one that names none.</summary>
    public static SandboxMode? Parse(string? word) => word?.Trim() switch
    {
        "auto" => SandboxMode.Auto,
        "required" => SandboxMode.Required,
        "off" => SandboxMode.Off,
        _ => null,
    };

    public static string Name(SandboxMode mode) => mode.ToString().ToLowerInvariant();
}

/// <summary>The <c>sandbox</c> section of <c>config.yaml</c>.</summary>
/// <param name="Mode">Applies to chats whose space says nothing; a space cannot loosen <see cref="SandboxMode.Required"/>.</param>
/// <param name="Network">Whether confined programs may reach the network, where a space says nothing.</param>
/// <param name="ReadOnly">More folders confined programs can read, as full paths.</param>
/// <param name="MemoryMegabytes">The most memory one run and its children may use together.</param>
/// <param name="Processes">The most processes one run may have at once.</param>
public sealed record SandboxSettings(
    SandboxMode Mode = SandboxMode.Auto,
    bool Network = false,
    IReadOnlyList<string>? ReadOnly = null,
    int MemoryMegabytes = 2048,
    int Processes = 512);

/// <summary>How the programs of one turn are run.</summary>
/// <param name="Mode">Whether they are confined.</param>
/// <param name="Network">Whether, confined, they may reach the network.</param>
public sealed record SandboxRule(SandboxMode Mode, bool Network)
{
    /// <summary>
    /// The space's settings over the global ones, except that a global <see cref="SandboxMode.Required"/> is final. Handed
    /// work takes the stricter of its own rule and its caller's. A space that cannot be read gets the global mode, with no
    /// network, since what it says is not known.
    /// </summary>
    public static SandboxRule For(SandboxSettings global, TurnScope scope)
    {
        var own = scope.Incomplete
            ? new SandboxRule(global.Mode, Network: false)
            : new SandboxRule(
                ModeFor(global, scope.Space?.Sandbox),
                scope.Space?.SandboxNetwork ?? global.Network);
        return scope.Caller is { } caller ? Stricter(own, For(global, caller)) : own;
    }

    /// <summary>The space's mode over the global one, except that a global <see cref="SandboxMode.Required"/> is final.</summary>
    public static SandboxMode ModeFor(SandboxSettings global, SandboxMode? space) =>
        global.Mode == SandboxMode.Required ? SandboxMode.Required : space ?? global.Mode;

    private static SandboxRule Stricter(SandboxRule one, SandboxRule other) =>
        new((SandboxMode)Math.Max((int)one.Mode, (int)other.Mode), one.Network && other.Network);
}

/// <summary>What one confined program may reach besides the system's folders.</summary>
/// <param name="Network">Whether it may reach the network.</param>
/// <param name="Writable">The folders it may change, as full paths. None of them may be in Enkidu's folders.</param>
/// <param name="StartIn">Where it starts, one of the folders it sees; null for its empty home folder.</param>
/// <param name="Own">Folders it may read even inside Enkidu's folders: a custom tool's own folder.</param>
public sealed record SandboxReach(bool Network, IReadOnlyList<string> Writable, string? StartIn, IReadOnlyList<string>? Own = null);

/// <summary>
/// Runs programs inside bubblewrap on Linux: they see the system's own folders read-only and the working folder
/// read-write, and nothing else of the user's, Enkidu's folders least of all. Found out once, when the service starts.
/// </summary>
public sealed class Sandbox
{
    /// <summary>The home folder of a confined program, empty at each start.</summary>
    public const string Home = "/tmp/home";

    private const int ProbeMilliseconds = 5000;

    private string FilesSentence =>
        " The file tools keep to the working folder too: they change only files in it, and read only it, the skills"
        + (ReadOnly.Count > 0 ? ", kept tool output and the folders the user listed as read-only." : " and kept tool output.");

    // Folders of the system that programs need, mounted read-only wherever they are folders; links are made again.
    private static readonly string[] SystemFolders = ["/usr", "/etc", "/opt"];

    private static readonly string[] SystemLinks = ["/bin", "/sbin", "/lib", "/lib32", "/lib64", "/libx32"];

    private readonly SandboxSettings _settings;
    private readonly IReadOnlyList<string> _hidden;
    private readonly Func<string, bool>? _opened;
    private readonly IReadOnlyList<string> _installed;
    private readonly IReadOnlyList<string> _system;
    private readonly string? _resolver;
    private readonly string? _bubblewrap;
    private readonly string? _scopeRunner;

    private Sandbox(
        SandboxSettings settings,
        IReadOnlyList<string> hidden,
        Func<string, bool>? opened,
        IReadOnlyList<string>? installed,
        IReadOnlyList<string> system,
        string? resolver,
        string? bubblewrap,
        string? scopeRunner,
        string? unavailable)
    {
        _settings = settings;
        // Both where they are said to be and where they really are, since a program may be given either.
        _hidden = FileReach.WithReal(hidden);
        _opened = opened;
        _installed = installed ?? [];
        _system = system;
        _resolver = resolver;
        _bubblewrap = bubblewrap;
        _scopeRunner = scopeRunner;
        Unavailable = unavailable;
    }

    /// <summary>Why programs cannot be confined on this computer; null when they can.</summary>
    public string? Unavailable { get; }

    /// <summary>Whether a confined run is held to the memory and process limits.</summary>
    public bool HasLimits => _scopeRunner is not null;

    public SandboxSettings Settings => _settings;

    /// <summary>Looks for bubblewrap and a user systemd manager, and tries each once.</summary>
    /// <param name="hidden">Folders no confined program may see: Enkidu's home and config folders.</param>
    /// <param name="opened">Says which paths inside them are not hidden after all, as the files agents make are kept there.</param>
    /// <param name="installed">
    /// Files of Enkidu's own installation, which no confined program or file tool may change even in a working folder.
    /// </param>
    public static Sandbox Detect(SandboxSettings settings, IReadOnlyList<string> hidden, Func<string, bool>? opened = null, IReadOnlyList<string>? installed = null)
    {
        if (!OperatingSystem.IsLinux())
        {
            return new Sandbox(settings, hidden, opened, installed, [], null, null, null, "Programs are confined on Linux only.");
        }

        var system = SystemMounts();
        var resolver = Resolver();
        if (OnPath("bwrap") is not { } bubblewrap)
        {
            return new Sandbox(settings, hidden, opened, installed, system, resolver, null, null, "bwrap is not installed. On Debian and Ubuntu: sudo apt install bubblewrap.");
        }

        if (Try(bubblewrap, [.. Isolated(network: false, system), "--", "true"]) is { } failure)
        {
            return new Sandbox(settings, hidden, opened, installed, system, resolver, null, null, $"bwrap could not make a sandbox here: {failure}");
        }

        var scopeRunner = OnPath("systemd-run") is { } runner && Try(runner, [.. Limits(settings), "true"]) is null ? runner : null;
        return new Sandbox(settings, hidden, opened, installed, system, resolver, bubblewrap, scopeRunner, null);
    }

    /// <summary>Says whether a program run under the mode is confined here.</summary>
    /// <param name="mode">The turn's mode; null runs programs as they are.</param>
    /// <exception cref="ToolException">The mode requires a sandbox there is not.</exception>
    public bool Confines(SandboxMode? mode) => mode switch
    {
        null or SandboxMode.Off => false,
        _ when Unavailable is null => true,
        SandboxMode.Required => throw new ToolException($"This conversation must confine what it runs, and this computer cannot: {Unavailable}"),
        _ => false,
    };

    /// <summary>
    /// Says whether the file tools of a turn with this mode keep to the working folder: wherever programs are confined, and
    /// under <see cref="SandboxMode.Required"/> even where they cannot be, as the file tools need no sandbox.
    /// </summary>
    public bool Bounds(SandboxMode? mode) => mode switch
    {
        null or SandboxMode.Off => false,
        SandboxMode.Required => true,
        _ => Unavailable is null,
    };

    /// <summary>The folders the user listed as readable, which a turn that keeps to its working folder may read too.</summary>
    public IReadOnlyList<string> ReadOnly => _settings.ReadOnly ?? [];

    /// <summary>Refuses a path that the file tools of a turn that keeps to its working folder may not use.</summary>
    /// <param name="shown">The path as it was given, and where it leads if that is elsewhere.</param>
    /// <param name="target">Where the path leads, with its links followed.</param>
    /// <param name="working">The conversation's folder; null when it has none.</param>
    /// <param name="readable">Folders that may be read, and not changed, even inside Enkidu's own: skills and kept output.</param>
    /// <param name="changing">Whether the file is to be changed, which only the working folder allows.</param>
    /// <exception cref="ToolException">The path is not one the turn may use.</exception>
    public void Keep(string shown, string target, string? working, IReadOnlyList<string> readable, bool changing)
    {
        if (!changing && Within(target, readable))
        {
            return;
        }

        if (changing && Within(target, _installed))
        {
            throw new ToolException(
                $"{shown} is Enkidu's own program, service file or extensions, which this conversation's file tools cannot change. The user can change it outside the chat.");
        }

        if (Shut(target))
        {
            throw new ToolException($"{shown} is in Enkidu's own folders, which this conversation's file tools cannot reach.");
        }

        // The working folder as a confined program finds it too, which is where the shell shows it to be.
        if (working is not null && Within(target, [working]))
        {
            return;
        }

        if (!changing && Within(target, ReadOnly))
        {
            return;
        }

        throw new ToolException(
            changing
                ? $"{shown} is outside the working folder, and this conversation's file tools change only files in it. Ask the user for a working folder that holds it."
                : $"{shown} is outside the working folder, and this conversation's file tools read only that folder, the skills, kept tool output and the folders the user listed as read-only. Ask the user for a working folder that holds it.");
    }

    /// <summary>Whether the path is in a hidden folder and not in a part of it that is open.</summary>
    private bool Shut(string path) => _hidden.Any(folder => FileReach.IsWithin(path, folder)) && _opened?.Invoke(path) != true;

    private static bool Within(string target, IEnumerable<string> folders) =>
        FileReach.WithReal(folders).Any(folder => FileReach.IsWithin(target, folder));

    /// <summary>
    /// Has a command run confined when the rule says so, with the working folder the one it may change and the rule's
    /// network.
    /// </summary>
    /// <param name="info">The program as it would run unconfined, in <paramref name="workingFolder"/>.</param>
    /// <param name="rule">The turn's rule; null runs it as it is.</param>
    /// <param name="workingFolder">The one folder it may change, as a full path.</param>
    /// <returns>Whether the program is confined.</returns>
    /// <exception cref="ToolException">The rule requires a sandbox there is not, or the folder is one of Enkidu's own.</exception>
    public bool Confine(ProcessStartInfo info, SandboxRule? rule, string workingFolder) =>
        Confine(info, rule?.Mode, new SandboxReach(rule?.Network == true, [workingFolder], workingFolder));

    /// <summary>Has the program run confined when the mode says so, by making it the last part of a bubblewrap command.</summary>
    /// <returns>Whether the program is confined.</returns>
    /// <exception cref="ToolException">The mode requires a sandbox there is not, or a folder to change is one of Enkidu's own.</exception>
    public bool Confine(ProcessStartInfo info, SandboxMode? mode, SandboxReach reach)
    {
        if (Wrap(info.FileName, info.ArgumentList, mode, reach) is not { } wrapped)
        {
            return false;
        }

        info.FileName = wrapped.Program;
        info.ArgumentList.Clear();
        foreach (var argument in wrapped.Arguments)
        {
            info.ArgumentList.Add(argument);
        }

        return true;
    }

    /// <summary>The program and arguments that run the program confined; null when the mode runs it as it is.</summary>
    /// <exception cref="ToolException">The mode requires a sandbox there is not, or a folder to change is one of Enkidu's own.</exception>
    public (string Program, IReadOnlyList<string> Arguments)? Wrap(
        string program, IEnumerable<string> arguments, SandboxMode? mode, SandboxReach reach)
    {
        if (!Confines(mode))
        {
            return null;
        }

        var writable = new List<string>();
        foreach (var given in reach.Writable)
        {
            // The folder as the system finds it, since a link to Enkidu's folders would be mounted as what it leads to.
            var folder = Real(given);
            if (Shut(folder) || Shut(given))
            {
                throw new ToolException($"The folder {given} is inside Enkidu's own folders, which a confined program cannot reach.");
            }

            writable.Add(folder);
        }

        var resolved = new SandboxReach(
            reach.Network, writable, reach.StartIn is { } start ? Real(start) : null, [.. (reach.Own ?? []).Select(Real)]);
        List<string> all = [.. Arguments(resolved), "--", program, .. arguments];
        if (_scopeRunner is null)
        {
            return (_bubblewrap!, all);
        }

        all.InsertRange(0, [.. Limits(_settings), _bubblewrap!]);
        return (_scopeRunner, all);
    }

    /// <summary>The folder with every link on the way followed, as a confined program would find it mounted.</summary>
    public static string Real(string folder) => FileReach.Real(folder);

    /// <summary>What the model is told about running programs and using files; null when they are as they are.</summary>
    public string? Describe(SandboxRule rule) => (rule.Mode, Unavailable) switch
    {
        (SandboxMode.Off, _) => null,
        (SandboxMode.Required, not null) =>
            "This conversation must confine what it runs, and this computer cannot, so the shell will refuse every command."
            + FilesSentence,
        (SandboxMode.Auto, not null) => null,
        _ => "Commands run with shell are confined: they can change files only in the working folder, they see the system's "
            + "programs but none of the user's other files, they start with an empty home folder that is lost afterwards, and "
            + (rule.Network ? "they can reach the network." : "they have no network.")
            + FilesSentence,
    };

    /// <summary>The bubblewrap arguments, before the program, for one run that reaches the folders as given.</summary>
    internal IReadOnlyList<string> Arguments(SandboxReach reach)
    {
        var arguments = Isolated(reach.Network, _system);
        arguments.AddRange(["--tmpfs", "/tmp", "--dir", Home, "--setenv", "HOME", Home, "--setenv", "TMPDIR", "/tmp"]);
        List<string> mounted = [.. SystemFolders];
        foreach (var folder in reach.Writable)
        {
            arguments.AddRange(["--bind", folder, folder]);
            mounted.Add(folder);
        }

        var installed = _installed.Select(Real).Distinct().Where(Path.Exists)
            .Where(file => reach.Writable.Any(folder => FileReach.IsWithin(file, folder)))
            .ToList();
        // A folder above a protected path can be moved aside and another made in its place, so each is made a mount point,
        // which cannot be moved. It has to be before anything is hidden: a folder mounted again shows all that is in it.
        foreach (var pinned in installed
            .SelectMany(file => reach.Writable.Where(folder => FileReach.IsWithin(file, folder)).SelectMany(folder => Between(folder, file)))
            .Distinct()
            .OrderBy(folder => folder.Length))
        {
            arguments.AddRange(["--bind", pinned, pinned]);
        }

        foreach (var extra in _settings.ReadOnly ?? [])
        {
            arguments.AddRange(["--ro-bind-try", extra, extra]);
            mounted.Add(extra);
        }

        // Name lookups read the file /etc/resolv.conf leads to, which may be outside the folders above.
        if (reach.Network && _resolver is not null)
        {
            arguments.AddRange(["--ro-bind-try", _resolver, _resolver]);
        }

        // After the mounts above, so that they cover whatever those showed of them.
        foreach (var hidden in _hidden.Where(hidden => mounted.Any(shown => FileReach.IsWithin(hidden, shown))))
        {
            arguments.AddRange(["--tmpfs", hidden]);
        }

        // A files folder is inside Enkidu's home, which a folder mounted above it may have covered just now.
        foreach (var folder in reach.Writable.Where(folder => _hidden.Any(hidden => FileReach.IsWithin(folder, hidden))))
        {
            arguments.AddRange(["--bind", folder, folder]);
        }

        // A protected folder is among Enkidu's own, which are hidden, and binding it here would show it again.
        foreach (var file in installed.Where(File.Exists))
        {
            arguments.AddRange(["--ro-bind", file, file]);
        }

        // Last, as a tool's own folder is inside Enkidu's and would be covered too.
        foreach (var own in reach.Own ?? [])
        {
            arguments.AddRange(["--ro-bind", own, own]);
        }

        arguments.AddRange(["--chdir", reach.StartIn ?? Home]);
        return arguments;
    }

    /// <summary>A sandbox as if found on a Linux computer with this layout, or found missing for the reason given.</summary>
    internal static Sandbox ForTests(
        SandboxSettings settings,
        IReadOnlyList<string> hidden,
        IReadOnlyList<string> system,
        string? resolver = null,
        bool limits = false,
        string? unavailable = null,
        Func<string, bool>? opened = null,
        IReadOnlyList<string>? installed = null) =>
        unavailable is null
            ? new(settings, hidden, opened, installed, system, resolver, "/usr/bin/bwrap", limits ? "/usr/bin/systemd-run" : null, null)
            : new(settings, hidden, opened, installed, system, resolver, null, null, unavailable);

    // The folders below one folder that lead to a file in it, outermost first.
    private static IEnumerable<string> Between(string folder, string file)
    {
        var current = folder;
        foreach (var part in Path.GetRelativePath(folder, file).Split(Path.DirectorySeparatorChar)[..^1])
        {
            yield return current = Path.Combine(current, part);
        }
    }

    private static List<string> Isolated(bool network, IReadOnlyList<string> system)
    {
        List<string> arguments = ["--unshare-all", .. network ? ["--share-net"] : Array.Empty<string>(), "--die-with-parent", "--new-session"];
        arguments.AddRange(system);
        arguments.AddRange(["--proc", "/proc", "--dev", "/dev"]);
        return arguments;
    }

    private static string[] Limits(SandboxSettings settings) =>
    [
        "--user", "--scope", "--quiet", "--collect",
        "-p", $"MemoryMax={settings.MemoryMegabytes}M", "-p", $"TasksMax={settings.Processes}", "--",
    ];

    // The read-only mounts of the system's folders, with the merged /bin and /lib links of newer systems made again as links.
    private static List<string> SystemMounts()
    {
        var arguments = new List<string>();
        foreach (var folder in SystemFolders)
        {
            arguments.AddRange(["--ro-bind-try", folder, folder]);
        }

        foreach (var path in SystemLinks)
        {
            if (new FileInfo(path).LinkTarget is { } target)
            {
                arguments.AddRange(["--symlink", target, path]);
            }
            else if (Directory.Exists(path))
            {
                arguments.AddRange(["--ro-bind", path, path]);
            }
        }

        return arguments;
    }

    private static string? Resolver()
    {
        var resolved = FileReach.Follow("/etc/resolv.conf", ["/"]).Target;
        return resolved == "/etc/resolv.conf" ? null : resolved;
    }

    private static string? OnPath(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory, name))
            .FirstOrDefault(File.Exists);

    // Null when the program ran and ended well; otherwise what went wrong.
    private static string? Try(string program, IEnumerable<string> arguments)
    {
        var info = new ProcessStartInfo(program) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(info)!;
            var errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(ProbeMilliseconds))
            {
                process.Kill(entireProcessTree: true);
                return $"it did not end within {ProbeMilliseconds / 1000} seconds.";
            }

            return process.ExitCode == 0 ? null : errors.Result.Trim() is { Length: > 0 } text ? text : $"exit code {process.ExitCode}.";
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException)
        {
            return exception.Message;
        }
    }
}
