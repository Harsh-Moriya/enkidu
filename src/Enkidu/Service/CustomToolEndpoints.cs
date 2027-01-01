using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.CustomTools;
using Enkidu.Core.Removal;
using Enkidu.Core.Spaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Serilog.Core;

namespace Enkidu.Service;

internal static class CustomToolEndpoints
{
    // Where what is replaced goes, in the home folder.
    private const string Removed = "removed";

    /// <param name="builtIn">The names of Enkidu's own tools, which a custom tool cannot take.</param>
    public static void MapCustomTools(
        this WebApplication app,
        EnkiduPaths paths,
        IReadOnlyCollection<string> builtIn,
        TrustedTools trusted,
        Secrets secrets,
        LiveLimits limits,
        TimeProvider time,
        RemovedBin bin,
        Logger logger)
    {
        app.MapGet(ApiV1.Tools, IResult (Guid? spaceId) =>
        {
            var space = SpaceLibrary.Find(paths, spaceId);
            if (spaceId is not null && space is null)
            {
                return ApiProblems.UnknownSpace();
            }

            // Inside a space, what a chat there is given; otherwise every tool there is, told apart by its space.
            var scan = space is null ? CustomToolLibrary.ScanAll(paths, builtIn) : CustomToolLibrary.Scan(paths, space.Name, builtIn);
            var problems = scan.Problems.Select(problem => new CustomToolProblem(problem.Folder, problem.Reason)).ToList();
            var items = new List<CustomToolInfo>();
            var updates = Drafts().Where(draft => draft.Update).ToList();
            foreach (var tool in scan.Tools)
            {
                try
                {
                    var (folder, problem) = ToolFolder.Read(tool.Folder);
                    if (folder is null)
                    {
                        problems.Add(new CustomToolProblem(tool.Space is null ? tool.Name : $"{tool.Space}:{tool.Name}", problem!));
                        continue;
                    }

                    items.Add(new CustomToolInfo(
                        tool.Name, tool.Description, tool.Space, TrustOf(tool.Space, tool.Name, folder.Hash), tool.Secrets,
                        updates.FirstOrDefault(draft => draft.Name == tool.Name && draft.Space == tool.Space)?.Folder));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    problems.Add(new CustomToolProblem(tool.Name, $"The folder could not be read: {exception.Message}"));
                }
            }

            return TypedResults.Ok(new CustomToolList(items, problems));
        });

        app.MapGet(ApiV1.ToolRoute, IResult (string name, string? space) =>
        {
            if (!IsPlace(space))
            {
                return ApiProblems.UnknownSpace();
            }

            return Existing(space, name) is { } folder
                ? Answer(() => TypedResults.Ok(Saved(space, folder) with
                {
                    Draft = Drafts().FirstOrDefault(draft => draft.Update && draft.Name == name && draft.Space == space)?.Folder,
                }))
                : NoSuchTool();
        });

        app.MapPut(ApiV1.ToolRoute, IResult (string name, string? space, SaveCustomToolRequest request) =>
        {
            if (!IsPlace(space))
            {
                return ApiProblems.UnknownSpace();
            }

            if (CustomToolFiles.FolderOf(paths, space, name) is not { } folder)
            {
                return Invalid("A tool's name has lowercase letters, digits and single hyphens only, and is at most 64 characters.");
            }

            if (request.Form is not { } form)
            {
                return Invalid("Give what the tool is.");
            }

            return Answer(() =>
            {
                var problem = CustomToolFiles.Problem(folder, form, request.ScriptFile, request.ScriptText, builtIn)
                    ?? SecretValues.Problem(request.Secrets, [.. form.Secrets]);
                if (problem is not null)
                {
                    return Invalid(problem);
                }

                if (request.Create && Existing(space, name) is not null)
                {
                    return Taken(name);
                }

                CustomToolFiles.Save(folder, form, request.ScriptFile, request.ScriptText);
                SecretValues.Store(secrets, request.Secrets);
                logger.Information("The user saved the custom tool {Tool} of space {Space}", name, space);
                return TypedResults.Ok(Saved(space, folder));
            });
        });

        app.MapDelete(ApiV1.ToolRoute, IResult (string name, string? space) =>
        {
            if (!IsPlace(space))
            {
                return ApiProblems.UnknownSpace();
            }

            if (Existing(space, name) is not { } folder)
            {
                return NoSuchTool();
            }

            return Answer(() =>
            {
                var kept = CustomToolFiles.Free(Kept(space, name));
                CustomToolFiles.Remove(folder, kept);
                trusted.Forget(space, name);
                bin.NoteTool(kept, folder);
                logger.Information("The user removed the custom tool {Tool} of space {Space}", name, space);

                // The folders it was written in would now be listed as tools not installed, so they go with it.
                foreach (var draft in Drafts().Where(draft => draft.Name == name && !draft.Update))
                {
                    try
                    {
                        Aside(draft);
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        // It stays listed as not installed, where it can be removed by itself.
                        logger.Warning(exception, "A folder of the removed tool {Tool} could not be moved", name);
                    }
                }

                return TypedResults.NoContent();
            });
        });

        // An update is shown with the tool it updates, not here.
        app.MapGet(ApiV1.ToolDrafts, () => new ToolDraftList([.. Drafts().Where(draft => !draft.Update)]));

        app.MapDelete(ApiV1.ToolDrafts, IResult (string? folder) =>
            Draft(folder) is { } draft
                ? Answer(() => Aside(draft)
                    ? TypedResults.NoContent()
                    : Invalid("This folder holds a place Enkidu works in, so it is not moved. Delete its TOOL.md instead."))
                : NoSuchDraft());

        app.MapGet(ApiV1.ToolDraftFiles, IResult (string? folder) =>
            Draft(folder) is { } draft
                ? Answer(() => TypedResults.Ok(Shown(draft.Folder) with { Update = Changes(draft) }))
                : NoSuchDraft());

        app.MapPost(ApiV1.ToolInstall, IResult (InstallToolRequest request) =>
        {
            if (!IsPlace(request.Space))
            {
                return ApiProblems.UnknownSpace();
            }

            if (Draft(request.Folder) is not { } draft)
            {
                return NoSuchDraft();
            }

            return Answer(() =>
            {
                var seen = Shown(draft.Folder);
                if (seen.Fingerprint != request.Fingerprint)
                {
                    return Changed();
                }

                // A draft that can be used has a name, which is its folder's, so it has a folder among the tools.
                if (seen.Problem is not null || CustomToolFiles.FolderOf(paths, request.Space, seen.Name) is not { } folder)
                {
                    return Invalid(seen.Problem ?? "This folder cannot be a tool.");
                }

                if (SecretValues.Problem(request.Secrets, [.. seen.Form!.Secrets]) is { } problem)
                {
                    return Invalid(problem);
                }

                if (!request.Replace && Existing(request.Space, seen.Name) is not null)
                {
                    return Taken(seen.Name);
                }

                // Judged before the old folder is moved away. An approval is carried only over the very tool that was compared.
                string? carried = null;
                if (draft.Update && request.Replaces is not null)
                {
                    if (Changes(draft) is not { } update || update.Replaces != request.Replaces)
                    {
                        return Changed();
                    }

                    carried = ToolUpdates.Carried(trusted.Find(request.Space, seen.Name), update.Replaces, update.Wider, request.Fingerprint);
                }

                var staging = Path.Combine(paths.StateDirectory, "tool-install", Guid.NewGuid().ToString("N"));
                var kept = CustomToolFiles.Free(Kept(request.Space, seen.Name));
                if (!CustomToolFiles.Install(draft.Folder, folder, staging, request.Fingerprint, kept))
                {
                    return Changed();
                }

                if (Directory.Exists(kept))
                {
                    bin.NoteTool(kept, folder);
                }

                if (carried is not null)
                {
                    trusted.Trust(request.Space, seen.Name, carried);
                }

                SecretValues.Store(secrets, request.Secrets);
                logger.Information("The user installed the custom tool {Tool} in space {Space} from {Folder}", seen.Name, request.Space, draft.Folder);
                return TypedResults.Ok(Saved(request.Space, folder));
            });
        });

        // Moves a folder a tool was written in to the removed. False for one that is, or holds, a place Enkidu works in.
        bool Aside(ToolDraftInfo draft)
        {
            var under = draft.Folder + Path.DirectorySeparatorChar;
            var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            if (Places().Prepend(paths.Home).Any(place => (Path.GetFullPath(place) + Path.DirectorySeparatorChar).StartsWith(under, comparison)))
            {
                return false;
            }

            var kept = CustomToolFiles.Free($"{Kept(draft.Space, draft.Name)}-written");
            CustomToolFiles.Remove(draft.Folder, kept);
            bin.NoteTool(kept, draft.Folder);
            logger.Information("The user removed the folder {Folder} of the tool {Tool}", draft.Folder, draft.Name);
            return true;
        }

        // Where a chat can have written a tool: the agents' files, the chat folder and the folders of spaces.
        IReadOnlyList<string> Places()
        {
            var spaces = SpaceLibrary.Scan(paths).Spaces;
            IEnumerable<string?> places =
            [
                paths.FilesDirectory, limits.ChatFolder,
                .. spaces.Select(space => paths.FilesDirectoryOf(space.Name)), .. spaces.Select(space => space.WorkingFolder),
            ];
            return [.. places.OfType<string>()];
        }

        // Where what is removed or replaced is kept.
        string Kept(string? space, string name) => Path.Combine(
            paths.Home, Removed, $"{time.GetLocalNow():yyyyMMdd-HHmmss}-tool-{(space is null ? "" : $"{space}-")}{name}");

        string TrustOf(string? space, string name, string hash)
        {
            var asked = trusted.Find(space, name);
            return TrustedTools.Covers(asked, hash, confined: true) ? ToolTrust.Trusted : asked is null ? ToolTrust.New : ToolTrust.Changed;
        }

        bool IsPlace(string? space) => space is null || SpaceLibrary.Scan(paths).Spaces.Any(one => one.Name == space);

        string? Existing(string? space, string name) =>
            CustomToolFiles.FolderOf(paths, space, name) is { } folder && File.Exists(Path.Combine(folder, CustomToolLibrary.FileName))
                ? folder
                : null;

        CustomToolDetails Details(string folder)
        {
            var (tool, problem) = CustomToolLibrary.Read(folder, builtIn);
            var (held, unreadable) = ToolFolder.Read(folder);
            return new CustomToolDetails(
                Path.GetFileName(folder),
                tool is null ? null : CustomToolFiles.FormOf(tool),
                problem ?? unreadable,
                Trust: null,
                SecretValues.States(secrets, tool?.Secrets ?? []),
                held is null ? [] : CustomToolFiles.Texts(folder, held),
                held?.Hash);
        }

        CustomToolDetails Saved(string? space, string folder)
        {
            var details = Details(folder);
            return details with { Trust = TrustOf(space, details.Name, details.Fingerprint ?? "") };
        }

        // A draft is shown with what keeps it from being installed, and only one that can all be read on a screen can be.
        CustomToolDetails Shown(string folder)
        {
            var details = Details(folder);
            return details.Problem is null && ToolFolder.Read(folder).Folder is { } held
                ? details with { Problem = CustomToolFiles.Unshown(held, details.Files) }
                : details;
        }

        // What the draft would change in the tool it updates; null when it is not an update of one that can be read.
        CustomToolUpdate? Changes(ToolDraftInfo draft) =>
            draft.Update && Existing(draft.Space, draft.Name) is { } installed
            && ToolFolder.Read(installed).Folder is { } before && ToolFolder.Read(draft.Folder).Folder is { } after
                ? ToolUpdates.Compare(draft.Space, installed, before, draft.Folder, after, trusted.Find(draft.Space, draft.Name), builtIn)
                : null;

        IReadOnlyList<ToolDraftInfo> Drafts()
        {
            var spaces = SpaceLibrary.Scan(paths).Spaces;
            return ToolUpdates.Sort(paths, spaces, CustomToolFiles.Drafts(
                Places(),
                [
                    paths.StateDirectory, Path.Combine(paths.Home, Removed), paths.ToolsDirectory,
                    .. spaces.Select(space => paths.ToolsDirectoryOf(space.Name)),
                ],
                builtIn));
        }

        // Only a folder that is listed is read or installed, so that no other path can be asked for.
        ToolDraftInfo? Draft(string? folder) => Drafts().FirstOrDefault(draft => draft.Folder == folder);
    }

    private static IResult Answer(Func<IResult> answer)
    {
        try
        {
            return answer();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Invalid($"The folder could not be read or written: {exception.Message}");
        }
    }

    private static IResult Taken(string name) =>
        ApiProblems.Result(StatusCodes.Status409Conflict, ErrorCodes.AlreadyExists, $"There is already a tool named {name} there.");

    private static IResult Changed() => ApiProblems.Result(
        StatusCodes.Status409Conflict, ErrorCodes.DraftChanged, "The folder changed since you looked at it. Read it again.");

    private static IResult NoSuchTool() =>
        ApiProblems.Result(StatusCodes.Status404NotFound, ErrorCodes.NotFound, "There is no such custom tool.");

    private static IResult NoSuchDraft() =>
        ApiProblems.Result(StatusCodes.Status404NotFound, ErrorCodes.NotFound, "There is no such folder to install.");

    private static IResult Invalid(string detail) =>
        ApiProblems.Result(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, detail);
}
