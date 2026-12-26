using System.CommandLine;
using System.Globalization;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>The commands <c>enkidu suggestions</c>, with <c>show</c>, <c>approve</c>, <c>edit</c> and <c>reject</c>.</summary>
internal static class SuggestionCommands
{
    private const int FewestIdCharacters = 4;

    public static Command Create(Installation installation, Func<TextWriter> openOutput)
    {
        var suggestions = new Command("suggestions", "List what Enkidu suggests changing and has not been answered, or answer one.");
        var space = KnowledgeCommands.SpaceOption();
        space.Description = "Only the suggestions of this space: a name from \"enkidu spaces\".";
        var rejected = new Option<bool>("--rejected") { Description = "List the ones that were rejected, which are not suggested again." };
        suggestions.Options.Add(space);
        suggestions.Options.Add(rejected);
        suggestions.SetAction(async (result, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var spaceId = await KnowledgeCommands.SpaceIdAsync(service, result.GetValue(space));
            var status = result.GetValue(rejected) ? SuggestionStatuses.Rejected : SuggestionStatuses.Waiting;
            var output = openOutput();
            foreach (var line in Lines((await service.ListSuggestionsAsync(CancellationToken.None, status, spaceId)).Items, status, TimeZoneInfo.Local))
            {
                await output.WriteLineAsync(line);
            }

            return 0;
        });

        suggestions.Subcommands.Add(Show(installation, openOutput));
        suggestions.Subcommands.Add(Approve(installation, openOutput));
        suggestions.Subcommands.Add(Edit(installation, openOutput));
        suggestions.Subcommands.Add(Reject(installation, openOutput));
        suggestions.Subcommands.Add(Review(installation, openOutput));
        return suggestions;
    }

    private static Command Review(Installation installation, Func<TextWriter> openOutput)
    {
        var space = KnowledgeCommands.SpaceOption();
        space.Description = "Review the chats of this space: a name from \"enkidu spaces\". Without it, the chats that are in no space.";
        var review = new Command(
            "review", "Make the weekly task that looks back over your chats for corrections and work that came again, and suggests from them. It is held until you release it.")
        {
            space,
        };
        review.SetAction(async (result, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var said = await service.CreateLearningReviewAsync(CancellationToken.None, await KnowledgeCommands.SpaceIdAsync(service, result.GetValue(space)));
            var output = openOutput();
            foreach (var line in said.Split('\n'))
            {
                await output.WriteLineAsync(TerminalText.Clean(line));
            }

            return 0;
        });
        return review;
    }

    private static Command Show(Installation installation, Func<TextWriter> openOutput)
    {
        var id = IdArgument("The suggestion to show, waiting or rejected");
        var show = new Command("show", "Show one suggestion and what it would change, without answering it.") { id };
        show.SetAction(async (result, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var found = await FindAsync(service, result.GetValue(id)!, rejectedToo: true);
            var output = openOutput();
            foreach (var line in Details(found, TimeZoneInfo.Local))
            {
                await output.WriteLineAsync(line);
            }

            return 0;
        });
        return show;
    }

    private static Command Approve(Installation installation, Func<TextWriter> openOutput)
    {
        var id = IdArgument("The suggestion to apply");
        var yes = new Option<bool>("--yes") { Description = "Apply it without asking." };
        var approve = new Command("approve", "Show what a suggestion would change, and apply it if you agree. Undo it with \"enkidu undo\".") { id, yes };
        approve.SetAction(async (result, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var found = await FindAsync(service, result.GetValue(id)!);
            var output = openOutput();
            if (found.Shown is null)
            {
                await output.WriteLineAsync(TerminalText.Clean($"This cannot be applied now: {found.Problem}"));
                await output.WriteLineAsync($"Change it with \"enkidu suggestions edit {ChatListing.ShortId(found.Id)}\", or reject it.");
                return 1;
            }

            if (!result.GetValue(yes))
            {
                if (Console.IsInputRedirected)
                {
                    throw new ServiceException("Approving asks first, and there is no one to ask. Add --yes to apply it anyway.");
                }

                foreach (var line in Details(found, TimeZoneInfo.Local))
                {
                    await output.WriteLineAsync(line);
                }

                await output.WriteAsync("\nApply this? [y/N] ");
                if (Console.ReadLine()?.Trim().ToLowerInvariant() is not ("y" or "yes"))
                {
                    return 1;
                }
            }

            foreach (var line in (await service.ApproveSuggestionAsync(found.Id, found.Shown, CancellationToken.None)).Split('\n'))
            {
                await output.WriteLineAsync(TerminalText.Clean(line));
            }

            return 0;
        });
        return approve;
    }

    private static Command Edit(Installation installation, Func<TextWriter> openOutput)
    {
        var id = IdArgument("The suggestion to change");
        var description = new Option<string?>("--description") { Description = "The description it would write." };
        var edit = new Command("edit", "Change the text or the description a suggestion would write, then approve it.") { id, description };
        var text = KnowledgeCommands.TextOptions(edit);
        edit.SetAction(async (result, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var found = await FindAsync(service, result.GetValue(id)!);
            var changed = await service.EditSuggestionAsync(found.Id, new EditSuggestionRequest(text(result), result.GetValue(description)), CancellationToken.None);
            var output = openOutput();
            foreach (var line in Details(changed, TimeZoneInfo.Local))
            {
                await output.WriteLineAsync(line);
            }

            return 0;
        });
        return edit;
    }

    private static Command Reject(Installation installation, Func<TextWriter> openOutput)
    {
        var id = IdArgument("The suggestion to turn down");
        var why = new Option<string?>("--why") { Description = "Why, in your words. It is kept with the rejection." };
        var reject = new Command("reject", "Turn a suggestion down. The same one is not suggested again.") { id, why };
        reject.SetAction(async (result, _) =>
        {
            using var service = await BackgroundService.ConnectAsync(installation, Console.Error, CancellationToken.None);
            var found = await FindAsync(service, result.GetValue(id)!);
            await openOutput().WriteLineAsync(TerminalText.Clean(await service.RejectSuggestionAsync(found.Id, result.GetValue(why), CancellationToken.None)));
            return 0;
        });
        return reject;
    }

    /// <summary>A line for each suggestion, cleared of what would steer the terminal, as every word of it comes from a model.</summary>
    public static IEnumerable<string> Lines(IReadOnlyList<SuggestionInfo> items, string status, TimeZoneInfo local)
    {
        if (items.Count == 0)
        {
            return [status == SuggestionStatuses.Waiting
                ? "Nothing is waiting. What Enkidu thinks is worth changing in memory, knowledge, skills, agents or spaces is listed here."
                : "Nothing was rejected."];
        }

        return items.SelectMany(item => new[]
        {
            $"{ChatListing.ShortId(item.Id)}  {Time(item.CreatedAt, local)}  {item.Kind,-9}  {item.Subject}{Where(item)}",
            $"    Why: {item.Reason}",
            item.Problem is null ? null : $"    Cannot be applied now: {item.Problem}",
            item.Note is null ? null : $"    You said: {item.Note}",
        }.OfType<string>()).Select(TerminalText.Clean);
    }

    /// <summary>One suggestion with the diff it would make, as it is put to the user before they answer.</summary>
    public static IEnumerable<string> Details(SuggestionInfo item, TimeZoneInfo local)
    {
        List<string> lines = [item.Subject, $"Why: {item.Reason}", $"Id {item.Id}, made {Time(item.CreatedAt, local)}, {item.Kind}{(item.Space is null ? "" : $", space {item.Space}")}"];
        if (item.ConversationId is { } chat)
        {
            lines.Add($"Chat: {item.ConversationTitle ?? "(untitled)"}, {chat}");
        }

        lines.Add("");
        if (item.Status == SuggestionStatuses.Rejected)
        {
            // Once it is answered there is no diff, as the files have moved on since, so the change is said in words.
            lines.Add($"It would have: {item.Action} {item.Kind}{(item.Target is null ? "" : $" {item.Target}")}");
            if (item.Match is { } match)
            {
                lines.Add($"The line with: {match}");
            }

            if ((item.Text ?? item.Description) is { } written)
            {
                lines.AddRange(written.Split('\n'));
            }

            lines.Add("");
            lines.Add(item.Note is null ? "You rejected this." : $"You rejected this, and said: {item.Note}");
        }
        else
        {
            lines.AddRange((item.Problem is null ? item.Diff ?? "" : $"Cannot be applied now: {item.Problem}").Split('\n'));
        }

        return lines.Select(TerminalText.Clean);
    }

    private static Argument<string> IdArgument(string what) =>
        new("id") { Description = $"{what}: its id, or the last characters of it as listed." };

    // Only a waiting suggestion can be answered, so the id is found among those, and among the rejected ones to be read.
    private static async Task<SuggestionInfo> FindAsync(ServiceClient service, string text, bool rejectedToo = false)
    {
        text = text.Trim();
        var found = (await service.ListSuggestionsAsync(CancellationToken.None)).Items;
        if (rejectedToo)
        {
            found = [.. found, .. (await service.ListSuggestionsAsync(CancellationToken.None, SuggestionStatuses.Rejected)).Items];
        }

        var which = rejectedToo ? "waiting or rejected" : "waiting";
        if (Guid.TryParse(text, out var id))
        {
            return found.FirstOrDefault(item => item.Id == id)
                ?? throw new ServiceException($"No {which} suggestion has the id {id}. \"enkidu suggestions\" lists them.");
        }

        var ending = text.Replace("-", "", StringComparison.Ordinal).ToLowerInvariant();
        var matching = ending.Length >= FewestIdCharacters && ending.All(char.IsAsciiHexDigit)
            ? found.Where(item => item.Id.ToString("N").EndsWith(ending, StringComparison.Ordinal)).ToArray()
            : [];
        return matching switch
        {
            [var only] => only,
            { Length: > 1 } => throw new ServiceException($"{matching.Length} suggestions have ids ending in {text}. Give more of the id."),
            _ => throw new ServiceException($"No {which} suggestion has an id ending {text}. \"enkidu suggestions\" lists them."),
        };
    }

    private static string Where(SuggestionInfo item) =>
        (item.Space is null ? "" : $"  [space {item.Space}]")
        + (item.ConversationId is null ? "" : $"  [chat: {item.ConversationTitle ?? ChatListing.ShortId(item.ConversationId.Value)}]");

    private static string Time(DateTimeOffset at, TimeZoneInfo local) =>
        TimeZoneInfo.ConvertTime(at, local).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
