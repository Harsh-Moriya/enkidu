using System.CommandLine;

namespace Enkidu.Cli;

/// <summary>The command <c>enkidu doctor</c>, which says what is wrong with this install and repairs it where it can.</summary>
internal static class DoctorCommands
{
    /// <param name="installation">How the install is examined.</param>
    /// <param name="openOutput">Gives where to write.</param>
    /// <param name="terminal">Where the answers come from.</param>
    /// <param name="startup">What is wrong with how Enkidu is started, which the CLI itself knows.</param>
    public static Command Create(
        Installation installation, Func<TextWriter> openOutput, ProviderTerminal terminal, Func<IEnumerable<DoctorFinding>> startup)
    {
        var fix = new Option<bool>("--fix") { Description = "Repair what can be repaired, asking before each change." };
        var doctor = new Command("doctor", "Say what is wrong with this install. It works with the service stopped.") { fix };
        doctor.SetAction(result =>
        {
            CliApp.RefuseRemote(installation, "doctor");
            var examine = installation.Examine ?? throw new ServiceException("This enkidu cannot examine itself.");
            var fixing = result.GetValue(fix);
            if (fixing && terminal.ReadKey is null)
            {
                throw new ServiceException("Repairing asks first, and there is no one to ask. Run `enkidu doctor --fix` at a terminal.");
            }

            var output = openOutput();
            IReadOnlyList<DoctorFinding> Look() => [.. examine().Concat(startup()).OrderBy(finding => !finding.Broken)];
            var found = Look();
            foreach (var finding in found)
            {
                output.WriteLine($"{(finding.Broken ? "Broken" : "Warning")}: {finding.Place}");
                output.WriteLine($"  {finding.Problem}");
                output.WriteLine($"  {finding.Remedy}");
                if (!fixing && finding.Repair is { } repair)
                {
                    output.WriteLine($"  `enkidu doctor --fix` can: {repair.Description}.");
                }

                output.WriteLine();
            }

            if (fixing && found.Any(finding => finding.Repair is not null))
            {
                Repair(found, output, terminal.ReadLine);
                found = Look();
            }

            var broken = found.Count(finding => finding.Broken);
            var warnings = found.Count - broken;
            output.WriteLine(found.Count == 0 ? "Nothing is wrong." : $"{broken} broken, {warnings} warning{(warnings == 1 ? "" : "s")}.");
            return broken > 0 ? 1 : 0;
        });
        return doctor;
    }

    /// <summary>A warning when the file that starts Enkidu at boot is there and is not the one this program writes.</summary>
    internal static IEnumerable<DoctorFinding> UnitFindings(string path, string unit) =>
        File.Exists(path) && File.ReadAllText(path) != unit
            ? [new DoctorFinding(false, path, "The file that starts Enkidu at boot is not the one this program writes.", "Run `enkidu startup on` to write it again.")]
            : [];

    private static void Repair(IReadOnlyList<DoctorFinding> found, TextWriter output, Func<string?> answer)
    {
        foreach (var finding in found)
        {
            if (finding.Repair is not { } repair)
            {
                continue;
            }

            if (repair.Change is { } change)
            {
                output.WriteLine($"{finding.Place} would change like this:");
                output.WriteLine(change);
            }

            output.Write($"{repair.Description}? [y/N] ");
            if (answer()?.Trim().ToLowerInvariant() is not ("y" or "yes"))
            {
                output.WriteLine("Left as it is.");
            }
            else
            {
                repair.Apply();
                output.WriteLine(finding.Place == "config.yaml"
                    ? "Done. A running service reads it when it next starts: `enkidu stop`, then start it."
                    : "Done.");
            }

            output.WriteLine();
        }
    }
}
