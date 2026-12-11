using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>How the spaces are shown and found.</summary>
internal static class SpaceListing
{
    /// <summary>What <c>/space</c> takes to start a chat in no space.</summary>
    public const string None = "none";

    /// <summary>A line for each space and each problem, cleared of what would steer the terminal, as the files are anyone's.</summary>
    public static IEnumerable<string> Lines(SpaceList spaces) => Listed(spaces).Select(TerminalText.Clean);

    private static IEnumerable<string> Listed(SpaceList spaces)
    {
        if (spaces.Items.Count == 0 && spaces.Problems.Count == 0)
        {
            yield return "There are no spaces.";
        }

        foreach (var space in spaces.Items)
        {
            var lead = space.Lead is null ? "" : $" [lead: {space.Lead}]";
            var folder = space.WorkingDirectory is null ? "" : $" [{space.WorkingDirectory}]";
            var sandbox = space.Sandbox is null ? "" : $" [sandbox: {space.Sandbox}]";
            var network = space.SandboxNetwork switch { true => " [network]", false => " [no network]", null => "" };
            yield return $"{space.Name}  {space.Description}{lead}{folder}{sandbox}{network}";
        }

        foreach (var problem in spaces.Problems)
        {
            yield return $"(Problem: {problem.Folder}. {problem.Reason})";
        }
    }

    /// <summary>The space of that name.</summary>
    /// <exception cref="ServiceException">There is none.</exception>
    public static async Task<SpaceInfo> FindAsync(ServiceClient service, string name, CancellationToken cancellationToken)
    {
        var spaces = await service.ListSpacesAsync(cancellationToken);
        return spaces.Items.FirstOrDefault(space => space.Name == name)
            ?? throw new ServiceException(
                spaces.Items.Count == 0
                    ? $"There is no space named {name}. There are no spaces."
                    : $"There is no space named {name}. The spaces are: {string.Join(", ", spaces.Items.Select(space => space.Name))}.");
    }
}
