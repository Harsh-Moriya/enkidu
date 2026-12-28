using Enkidu.Contracts;
using Enkidu.Core.Agents;
using Enkidu.Core.Changes;
using Enkidu.Core.Skills;
using Enkidu.Core.Spaces;
using Enkidu.Core.Tools;
using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace Enkidu.Core.Team;

public enum TeamKind
{
    Space,
    Agent,
    Skill,
}

/// <summary>A change to a task that has been checked and not yet made.</summary>
/// <param name="Summary">What the user is asked to allow: the files as they would be, and what that opens up.</param>
/// <param name="Apply">Makes the change and says what was done.</param>
public sealed record TeamPlan(string Summary, Func<string> Apply);

/// <summary>Why a change was not made.</summary>
/// <param name="code">One of <see cref="ErrorCodes"/>.</param>
/// <param name="message">What is wrong, for whoever asked.</param>
public sealed class TeamException(string code, string message) : Exception(message)
{
    public string Code => code;
}

/// <summary>
/// Creates, changes, renames and removes spaces, agents and skills, so that their files are written the same way whoever asks.
/// Nothing is saved that would not be read back, and no <c>policy.yaml</c> is ever written.
/// </summary>
/// <param name="paths">Where the spaces and agents are.</param>
/// <param name="toolNames">The tools there are, so that an agent is not given one that does not exist.</param>
/// <param name="time">Dates the folders that are removed.</param>
/// <param name="log">Makes and records each change.</param>
public sealed class TeamEditor(EnkiduPaths paths, IReadOnlyCollection<string> toolNames, TimeProvider time, ChangeLog log)
{
    private static readonly string[] SpaceFields = ["description", "instructions", "lead", "working_folder"];

    private static readonly string[] AgentFields =
        ["description", "instructions", "model", "reasoning", "tools", "delegates_to", "delegates_to_spaces"];

    private static readonly string[] SkillFields = ["description", "instructions"];

    /// <summary>Makes a plan and carries it out, with nothing else changing in between.</summary>
    /// <exception cref="TeamException">The change cannot be made.</exception>
    public string Make(Func<TeamEditor, HomePlan> plan, ChangeOrigin origin = default)
    {
        try
        {
            return log.Make(() => plan(this).Change, origin);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new TeamException(ErrorCodes.InvalidRequest, $"The files could not be changed: {exception.Message}");
        }
    }

    /// <param name="kind">What to make.</param>
    /// <param name="name">Its name; <c>space:name</c> for an agent of a space.</param>
    /// <param name="change">What its file says. A description is required.</param>
    public HomePlan Create(TeamKind kind, string name, DefinitionChange change)
    {
        var target = Parse(kind, name);
        if (Directory.Exists(target.Folder))
        {
            throw new TeamException(ErrorCodes.AlreadyExists, $"There is already a folder at {Shown(target.Folder)}.");
        }

        if (string.IsNullOrWhiteSpace(change.Description))
        {
            throw Invalid("A description is required.");
        }

        change = AsWritten(target, change);
        Check(target, change);
        var text = Rewrite("---\n---\n", change, target.Name);
        Verify(target, text);
        var opens = Opens(target, before: null, change);
        var id = Guid.CreateVersion7();
        return new HomePlan(
            $"Create {Shown(target.File)}:\n{Diff.Whole(text)}{Lines(opens)}",
            new HomeChange(
                KindOf(target),
                target.Kind == TeamKind.Space ? id : log.SpaceIdOf(target.Space),
                $"Created {target.What}",
                $"Created {target.What}, in {Shown(target.File)}.{Lines(opens)}",
                // A skill follows the format other tools share, so it gets no id of ours.
                new ChangeDetail(
                    [new FolderMove(null, Shown(target.Folder))],
                    [new FileEdit(Shown(target.File), null, target.Kind == TeamKind.Skill ? text : FrontMatter.WithId(text, id))])));
    }

    /// <summary>What a space's or an agent's file says now, as the change that would write it.</summary>
    /// <param name="name">Its name; <c>space:name</c> for an agent of a space.</param>
    public DefinitionChange Read(TeamKind kind, string name)
    {
        if (kind == TeamKind.Space && SpaceLibrary.Scan(paths).Spaces.FirstOrDefault(listed => listed.Name == name) is { } space)
        {
            return new DefinitionChange(space.Name, space.Description, space.Body, space.Lead, space.WorkingFolder);
        }

        if (kind == TeamKind.Agent && AgentLibrary.ScanAll(paths).Agents.FirstOrDefault(listed => listed.QualifiedName == name) is { } agent)
        {
            return new DefinitionChange(
                agent.QualifiedName, agent.Description, agent.Body, Model: agent.Model, Reasoning: agent.Reasoning,
                Tools: agent.Tools, DelegatesTo: agent.DelegatesTo, DelegatesToSpaces: agent.DelegatesToSpaces);
        }

        throw new TeamException(ErrorCodes.NotFound, $"There is no {kind.ToString().ToLowerInvariant()} named {name}.");
    }

    /// <summary>Changes what a file says, or renames the space or agent when the change names another name.</summary>
    public HomePlan Edit(TeamKind kind, string name, DefinitionChange change)
    {
        var target = Existing(kind, name);
        if (change.Name is { } asked && Own(target.Space, asked) is var renamed && renamed != target.Name)
        {
            return change with { Name = null } == new DefinitionChange()
                ? Rename(target, renamed)
                : throw Invalid("Rename on its own, and make other changes separately.");
        }

        if (change with { Name = null } == new DefinitionChange())
        {
            throw Invalid("Say what to change.");
        }

        change = AsWritten(target, change);
        Check(target, change);
        var before = SharedFile.ReadAllText(target.File);
        var after = Rewrite(before, change);
        if (after == before)
        {
            throw Invalid("That is how it is already.");
        }

        Verify(target, after);
        var opens = Opens(target, FrontMatterEdit.Front(before), change);
        return new HomePlan(
            $"Change {Shown(target.File)}:\n{Diff.Whole(before.ReplaceLineEndings("\n"), after.ReplaceLineEndings("\n"))}{Lines(opens)}",
            new HomeChange(
                KindOf(target),
                SpaceOf(target),
                $"Changed {target.What}",
                $"Changed {target.What}, in {Shown(target.File)}.{Lines(opens)}",
                new ChangeDetail([], [new FileEdit(Shown(target.File), before, after)])));
    }

    /// <summary>Moves the folder out of the way, keeping everything in it.</summary>
    public HomePlan Remove(TeamKind kind, string name)
    {
        var target = Existing(kind, name);
        RefuseLead(target);
        var left = Referring(target)
            .Where(reference => reference.Dangles)
            .Select(reference => $"{reference.Key} in {Shown(reference.File)} still names it.")
            .ToArray();
        var held = kind switch
        {
            TeamKind.Space => "\nIts agents, skills and memory go with it.",
            TeamKind.Skill => "\nEvery file in its folder goes with it.",
            _ => "\nIts memory goes with it.",
        };
        var removed = Path.Combine(paths.Home, "removed");
        var stem = $"{time.GetLocalNow():yyyyMMdd-HHmmss}-{kind.ToString().ToLowerInvariant()}-{target.Shown.Replace(':', '-')}";
        var destination = Path.Combine(removed, stem);
        for (var copy = 2; Directory.Exists(destination); copy++)
        {
            destination = Path.Combine(removed, $"{stem}-{copy}");
        }

        return new HomePlan(
            $"Remove {target.What}: {Shown(target.Folder)} moves into removed/, where it is kept.{held}{Lines(left)}",
            new HomeChange(
                KindOf(target),
                SpaceOf(target),
                $"Removed {target.What}",
                $"Removed {target.What}. Its folder is now {Shown(destination)}.{Lines(left)}",
                new ChangeDetail([new FolderMove(Shown(target.Folder), Shown(destination))], [])));
    }

    // Every chat keeps the id in the file, so only the folder, the name and what refers to the name change.
    private HomePlan Rename(Target target, string newName)
    {
        RefuseLead(target);
        var renamed = Parse(target.Kind, target.Space is null ? newName : $"{target.Space}:{newName}");
        var taken = target.Kind != TeamKind.Agent
            ? Directory.Exists(renamed.Folder)
            // A name another agent has could silently come to mean that one wherever it is written.
            : Directory.Exists(renamed.Folder) || AgentLibrary.ScanAll(paths).Agents.Any(agent =>
                agent.Name == newName && (target.Space is null || agent.Space is null || agent.Space == target.Space));
        if (taken)
        {
            throw new TeamException(ErrorCodes.AlreadyExists, $"The name {newName} is taken.");
        }

        var ownBefore = SharedFile.ReadAllText(target.File);
        var own = Rewrite(ownBefore, new DefinitionChange(), newName);
        Verify(renamed, own);
        var updates = new List<(string File, string Key, string Before, string Text)>();
        var notes = new List<string>();
        foreach (var reference in Referring(target))
        {
            string[] names = reference.KeepsOld
                ? [.. reference.Names, newName]
                : [.. reference.Names.Select(listed => listed == target.Name ? newName : listed)];
            var change = reference.Key switch
            {
                "lead" => new DefinitionChange(Lead: newName),
                "delegates_to" => new DefinitionChange(DelegatesTo: names),
                _ => new DefinitionChange(DelegatesToSpaces: names),
            };
            var before = SharedFile.ReadAllText(reference.File);
            var text = Rewrite(before, change);
            if (FrontMatterEdit.Readable(text) is null)
            {
                updates.Add((reference.File, reference.Key, before, text));
            }
            else
            {
                notes.Add($"Change {reference.Key} in {Shown(reference.File)} by hand.");
            }
        }

        string[] also = [.. updates.Select(update => $"It changes {update.Key} in {Shown(update.File)}."), .. notes];
        // A file inside the folder is written where the folder now is.
        var moved = target.Folder + Path.DirectorySeparatorChar;
        string Moved(string file) => file.StartsWith(moved, StringComparison.Ordinal) ? Path.Combine(renamed.Folder, file[moved.Length..]) : file;
        return new HomePlan(
            $"Rename {target.What} to {renamed.Shown}: {Shown(target.Folder)} becomes {Shown(renamed.Folder)}.{Lines(also)}",
            new HomeChange(
                KindOf(target),
                SpaceOf(target),
                $"Renamed {target.What} to {renamed.Shown}",
                $"Renamed {target.What} to {renamed.Shown}.{Lines(also)}",
                new ChangeDetail(
                    [new FolderMove(Shown(target.Folder), Shown(renamed.Folder))],
                    [new FileEdit(Shown(renamed.File), ownBefore, own), .. updates.Select(update => new FileEdit(Shown(Moved(update.File)), update.Before, update.Text))])));
    }

    /// <summary>Where a name of the target is written.</summary>
    /// <param name="File">The file that names it.</param>
    /// <param name="Key">The field that does.</param>
    /// <param name="Names">What the field holds.</param>
    /// <param name="KeepsOld">Another still goes by the name there, so a new name is added beside the old.</param>
    /// <param name="Dangles">Without the target the name there means nothing.</param>
    private sealed record Reference(string File, string Key, IReadOnlyList<string> Names, bool KeepsOld, bool Dangles);

    private IEnumerable<Reference> Referring(Target target)
    {
        // Nothing names a skill: an agent finds one by what it is for.
        if (target.Kind == TeamKind.Skill)
        {
            return [];
        }

        var agents = AgentLibrary.ScanAll(paths).Agents.Where(agent => agent.Id != Guid.Empty).ToList();
        if (target.Kind == TeamKind.Space)
        {
            return agents
                .Where(agent => agent.DelegatesToSpaces?.Contains(target.Name) == true)
                .Select(agent => new Reference(FileOf(agent), "delegates_to_spaces", agent.DelegatesToSpaces!, false, true))
                .ToList();
        }

        var namesakes = agents.Where(agent => agent.Name == target.Name && agent.Space != target.Space).ToList();
        // Inside a space a name means the space's own agent, and one of the user's only when it has none.
        bool Means(string space) => space == target.Space
            || (target.Space is null && namesakes.All(agent => agent.Space != space));
        // Written in a space, the name still means something afterwards only when one of the user's own agents has it.
        var gone = target.Space is null || namesakes.All(agent => agent.Space is not null);

        var leads = SpaceLibrary.Scan(paths).Spaces
            .Where(space => space.Lead == target.Name && Means(space.Name))
            .Select(space => new Reference(
                Path.Combine(paths.SpacesDirectory, space.Name, SpaceLibrary.FileName), "lead", [space.Lead!], false, gone));
        var delegates = agents
            .Where(agent => agent.DelegatesTo?.Contains(target.Name) == true && (agent.Space is null || Means(agent.Space)))
            .Select(agent => agent.Space is not null
                ? new Reference(FileOf(agent), "delegates_to", agent.DelegatesTo!, false, gone)
                // Outside a space the name could be meant for any agent that goes by it.
                : new Reference(FileOf(agent), "delegates_to", agent.DelegatesTo!, namesakes.Count > 0, namesakes.Count == 0));
        // An agent's own file is not left pointing at itself once it is gone.
        return leads.Concat(delegates).Where(reference => reference.File != target.File).ToList();
    }

    private string FileOf(AgentDefinition agent) => Path.Combine(paths.AgentsDirectoryOf(agent.Space), agent.Name, AgentLibrary.FileName);

    private sealed record Target(TeamKind Kind, string? Space, string Name, string Folder)
    {
        public string Shown => Space is null ? Name : $"{Space}:{Name}";

        public string What => Kind switch
        {
            TeamKind.Space => $"the space {Name}",
            TeamKind.Skill => $"the skill {Shown}",
            _ => $"the agent {Shown}",
        };

        public string File => Path.Combine(
            Folder, Kind switch { TeamKind.Space => SpaceLibrary.FileName, TeamKind.Skill => SkillLibrary.FileName, _ => AgentLibrary.FileName });
    }

    // A name becomes part of a path, so it is held to the shape of a name before anything is looked up by it.
    private Target Parse(TeamKind kind, string name)
    {
        var colon = kind != TeamKind.Space ? name.IndexOf(':') : -1;
        var space = colon < 0 ? null : name[..colon];
        var own = name[(colon + 1)..];
        if (!FrontMatter.IsName(own) || (space is not null && !FrontMatter.IsName(space)))
        {
            throw Invalid($"A name has lowercase letters, digits and single hyphens only, and is at most {FrontMatter.LongestName} characters.");
        }

        if (space is not null && SpaceLibrary.Scan(paths).Spaces.All(listed => listed.Name != space))
        {
            throw new TeamException(ErrorCodes.NotFound, $"There is no space named {space}.");
        }

        var folder = kind switch
        {
            TeamKind.Space => Path.Combine(paths.SpacesDirectory, own),
            TeamKind.Skill => Path.Combine(paths.SkillsDirectoryOf(space), own),
            _ => Path.Combine(paths.AgentsDirectoryOf(space), own),
        };
        return new Target(kind, space, own, folder);
    }

    private Target Existing(TeamKind kind, string name)
    {
        var target = Parse(kind, name);
        return File.Exists(target.File)
            ? target
            : throw new TeamException(ErrorCodes.NotFound, $"There is no {kind.ToString().ToLowerInvariant()} named {name}.");
    }

    private static void RefuseLead(Target target)
    {
        if (target is { Kind: TeamKind.Agent, Space: null, Name: AgentDefinition.OrchestratorName })
        {
            throw Invalid($"{AgentDefinition.OrchestratorName} is the lead agent, and cannot be renamed or removed.");
        }
    }

    // In a space's own files its agents go by their bare names, so space:name given there means the same agent.
    private static DefinitionChange AsWritten(Target target, DefinitionChange change)
    {
        var inside = target.Kind == TeamKind.Space ? target.Name : target.Space;
        return change with
        {
            Lead = change.Lead is { } lead ? Own(inside, lead) : null,
            DelegatesTo = change.DelegatesTo?.Select(name => Own(inside, name)).ToArray(),
        };
    }

    private static string Own(string? space, string name) =>
        space is not null && name.StartsWith($"{space}:", StringComparison.Ordinal) ? name[(space.Length + 1)..] : name;

    // What the loader does not check, or only reports once the file is saved.
    private void Check(Target target, DefinitionChange change)
    {
        var allowed = target.Kind switch { TeamKind.Space => SpaceFields, TeamKind.Skill => SkillFields, _ => AgentFields };
        var given = Fields(change).Select(field => field.Key).Concat(change.Instructions is null ? [] : ["instructions"]);
        var what = target.Kind switch { TeamKind.Space => "A space", TeamKind.Skill => "A skill", _ => "An agent" };
        if (given.FirstOrDefault(field => !allowed.Contains(field)) is { } foreign)
        {
            throw Invalid($"{what} has no {foreign}.");
        }

        var removable = allowed.Except(["description", "instructions"]).ToArray();
        if (change.Unset?.FirstOrDefault(field => !removable.Contains(field)) is { } kept)
        {
            throw Invalid(removable.Length == 0 ? $"{what} has nothing that can be unset." : $"{kept} cannot be unset. What can: {string.Join(", ", removable)}.");
        }

        if (change.Unset?.FirstOrDefault(field => given.Contains(field)) is { } both)
        {
            throw Invalid($"{both} cannot be set and unset at once.");
        }

        if (change.WorkingFolder is { } folder && !(Path.IsPathFullyQualified(folder) && Directory.Exists(folder)))
        {
            throw Invalid($"The working folder must be the full path of a folder that exists, not \"{folder}\".");
        }

        if (target.Kind == TeamKind.Skill)
        {
            return;
        }

        // A space that is being made has no agents of its own yet.
        var inside = target.Kind == TeamKind.Space ? target.Name : target.Space;
        var agents = AgentLibrary.Scan(paths, inside).Agents.Select(agent => agent.Name).ToHashSet();
        if (change.Lead is { } lead && !agents.Contains(lead))
        {
            throw Invalid($"There is no agent named {lead} to lead the space.");
        }

        // A global agent works in any space, so it may name an agent of any.
        if (target.Space is null && target.Kind == TeamKind.Agent)
        {
            agents = AgentLibrary.ScanAll(paths).Agents.Select(agent => agent.Name).ToHashSet();
        }

        Unknown(change.Tools, toolNames, "tool");
        Unknown(change.DelegatesTo, agents, "agent");
        Unknown(change.DelegatesToSpaces, SpaceLibrary.Scan(paths).Spaces.Select(space => space.Name).ToHashSet(), "space");

        static void Unknown(IReadOnlyList<string>? listed, IReadOnlyCollection<string> known, string what)
        {
            if (listed?.Where(name => !known.Contains(name)).ToArray() is { Length: > 0 } unknown)
            {
                throw Invalid($"There is no {what} named {string.Join(", ", unknown)}.");
            }
        }
    }

    // What the change lets happen that did not before, said apart from the file so that it is not missed.
    private static string[] Opens(Target target, Dictionary<string, object?>? before, DefinitionChange change)
    {
        var opens = new List<string>();
        if (change.WorkingFolder is { } folder)
        {
            opens.Add($"Chats of this space can read everything in {folder} without asking.");
        }

        if (target.Kind == TeamKind.Agent)
        {
            IEnumerable<string> Added(string key, IReadOnlyList<string> now) =>
                now.Except((before?.GetValueOrDefault(key) as IEnumerable<object>)?.Select(name => $"{name}") ?? []);

            var every = (before is null && change.Tools is null) || (change.Unset?.Contains("tools") == true && before?.ContainsKey("tools") == true);
            if (every)
            {
                opens.Add("It has every tool, as far as your policy allows.");
            }
            else if (change.Tools is { } tools && before?.ContainsKey("tools") == true && Added("tools", tools).ToArray() is { Length: > 0 } gained)
            {
                opens.Add($"It gains these tools: {string.Join(", ", gained)}.");
            }

            string[] reached =
            [
                .. Added("delegates_to", change.DelegatesTo ?? []),
                .. Added("delegates_to_spaces", change.DelegatesToSpaces ?? []).Select(space => $"the space {space}"),
            ];
            if (reached.Length > 0)
            {
                opens.Add($"It may hand work to: {string.Join(", ", reached)}.");
            }
        }

        return [.. opens];
    }

    private static IEnumerable<(string Key, object Value)> Fields(DefinitionChange change)
    {
        (string Key, object? Value)[] fields =
        [
            ("description", change.Description is { } description ? FrontMatter.OneLine(description) : null),
            ("lead", change.Lead),
            ("working_folder", change.WorkingFolder),
            ("model", change.Model),
            ("reasoning", change.Reasoning),
            ("tools", change.Tools),
            ("delegates_to", change.DelegatesTo),
            ("delegates_to_spaces", change.DelegatesToSpaces),
        ];
        return fields.Where(field => field.Value is not null).Select(field => (field.Key, field.Value!));
    }

    private static string Rewrite(string text, DefinitionChange change, string? newName = null) =>
        FrontMatterEdit.Rewrite(text, Fields(change), change.Unset, change.Instructions, newName);

    private static void Verify(Target target, string text)
    {
        var problem = FrontMatterEdit.Readable(text) ?? target.Kind switch
        {
            TeamKind.Space => SpaceLibrary.Problem(target.Name, text),
            TeamKind.Skill => SkillLibrary.Problem(target.Name, text),
            _ => AgentLibrary.Problem(target.Space, target.Name, text),
        };
        if (problem is not null)
        {
            throw Invalid(problem);
        }
    }

    private static string KindOf(Target target) => target.Kind switch
    {
        TeamKind.Space => ChangeKinds.Space,
        TeamKind.Skill => ChangeKinds.Skill,
        _ => ChangeKinds.Agent,
    };

    // A space's own files belong to it, and so do those of the agents inside it.
    private Guid? SpaceOf(Target target) => log.SpaceIdOf(target.Kind == TeamKind.Space ? target.Name : target.Space);

    private string Shown(string path) => Path.GetRelativePath(paths.Home, path).Replace('\\', '/');

    private static string Lines(IEnumerable<string> notes) => string.Concat(notes.Select(note => $"\n{note}"));

    private static TeamException Invalid(string message) => new(ErrorCodes.InvalidRequest, message);
}
