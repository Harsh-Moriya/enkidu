using System.Globalization;

namespace Enkidu.Core.Conversations;

/// <summary>The instructions a model is given ahead of every conversation.</summary>
public static class SystemPrompt
{
    private const string Base =
        "You are Enkidu, a personal assistant running on the user's own computer. Answer plainly, and say so when "
        + "you do not know something or could not do it.";

    /// <summary>Reads the user's files afresh each time, so that an edit applies to the next message.</summary>
    public static string Build(EnkiduPaths paths, TimeProvider time)
    {
        var system = OperatingSystem.IsWindows() ? "Windows" : "Linux";
        var today = time.GetLocalNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string?[] parts =
        [
            Base,
            Section("Instructions from ENKIDU.md", paths.InstructionsFile),
            Section("About the user, from USER.md", paths.UserFile),
            // Last, so that the part that changes from day to day follows the parts that do not.
            $"# Where you are\n\nThe computer runs {system}. Today is {today}.",
        ];
        return string.Join("\n\n", parts.OfType<string>());
    }

    private static string? Section(string title, string file)
    {
        var content = File.Exists(file) ? SharedFile.ReadAllText(file).Trim() : "";
        return content.Length == 0 ? null : $"# {title}\n\n{content}";
    }
}
