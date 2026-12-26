using Enkidu.Contracts;
using Enkidu.Core.Agents;
using Enkidu.Core.Changes;
using Enkidu.Core.Conversations;
using Enkidu.Core.Knowledge;
using Enkidu.Core.Learning;
using Enkidu.Core.Spaces;
using Enkidu.Core.Team;

namespace Enkidu.Core.Tests;

public sealed class SuggestionTests : IDisposable
{
    private readonly TemporaryStore _store = new();
    private readonly TeamEditor _team;
    private readonly Suggestions _suggestions;

    public SuggestionTests()
    {
        _team = new TeamEditor(_store.Paths, ["read_file"], TimeProvider.System, _store.Changes);
        _suggestions = new Suggestions(
            _store.Database, _store.Paths, _store.Changes, _team, new KnowledgeEditor(_store.Paths, TimeProvider.System, _store.Changes), TimeProvider.System);
    }

    public void Dispose() => _store.Dispose();

    private string Home(string path) => Path.Combine(_store.Paths.Home, path);

    private string Read(string path) => File.ReadAllText(Home(path));

    private Guid Suggest(SuggestedChange change, Guid? space = null, Guid? chat = null) =>
        _suggestions.Add(change, "A subject", "A reason", space, new ChangeOrigin(chat)).Id;

    private string Approve(Guid id) => _suggestions.Approve(id, _suggestions.Find(id)!.Shown!);

    // The newest change that stands, since an undo is a change of its own.
    private void Undo() =>
        _store.Changes.Undo(_store.Changes.List(null, null, 50).First(change => change.UndoesId is null && change.UndoneAt is null).Id);

    private Guid MakeSpace(string name = "work")
    {
        _team.Make(editor => editor.Create(TeamKind.Space, name, new(Description: "Work.")));
        return SpaceLibrary.Scan(_store.Paths).Spaces.Single(space => space.Name == name).Id;
    }

    private Guid MakeAgent(string name = "writer", string? space = null)
    {
        _team.Make(editor => editor.Create(TeamKind.Agent, space is null ? name : $"{space}:{name}", new(Description: "Writes.", Instructions: "Be brief.")));
        return AgentLibrary.ScanAll(_store.Paths).Agents.Single(agent => agent.Name == name).Id;
    }

    // A clock is set back now and then, under WSL by a second or two every half minute.
    [Fact]
    public void Suggestions_are_listed_in_the_order_they_were_made_when_the_clock_was_set_back_between_them()
    {
        var time = new SettableTime { Now = new(2026, 12, 25, 12, 0, 2, TimeSpan.Zero) };
        var suggestions = new Suggestions(
            _store.Database, _store.Paths, _store.Changes, _team, new KnowledgeEditor(_store.Paths, time, _store.Changes), time);
        var first = suggestions.Add(new("memory", "add", "user", Text: "Likes tea."), "Tea", "Said so.", null, default).Id;
        time.Now = time.Now.AddSeconds(-2);
        var second = suggestions.Add(new("memory", "add", "user", Text: "Likes tabs."), "Tabs", "Said so.", null, default).Id;

        Assert.Equal([first, second], suggestions.List("waiting", null).Select(info => info.Id));
        var alike = Assert.Throws<AlikeSuggestionsException>(() =>
            suggestions.Add(new("memory", "add", "user", Text: "Likes chalk."), "Chalk", "Said so.", null, default, beside: false));
        Assert.Equal(["Tabs", "Tea"], alike.Alike.Select(other => other.Subject));
        suggestions.Reject(first, null);
        suggestions.Reject(second, null);
        Assert.Equal([second, first], suggestions.List("rejected", null).Select(info => info.Id));
    }

    [Fact]
    public void A_memory_line_is_added_replaced_and_removed_when_approved_and_each_is_undone()
    {
        var before = Read("USER.md");

        Approve(Suggest(new("memory", "add", "user", Text: "Prefers tea.")));
        Assert.Contains("- Prefers tea.", Read("USER.md"));
        Approve(Suggest(new("memory", "replace", "user", Text: "Prefers green tea.", Match: "tea")));
        Assert.DoesNotContain("- Prefers tea.", Read("USER.md"));
        Approve(Suggest(new("memory", "remove", "user", Match: "green tea")));
        Assert.DoesNotContain("tea", Read("USER.md"));

        Undo();
        Assert.Contains("- Prefers green tea.", Read("USER.md"));
        Undo();
        Undo();
        Assert.Equal(before, Read("USER.md"));
    }

    [Fact]
    public void The_memory_of_an_agent_and_of_a_space_goes_to_that_agent_and_that_space()
    {
        var space = MakeSpace();
        var writer = MakeAgent();

        Approve(Suggest(new("memory", "add", "agent", AgentId: writer, Text: "Writes short.")));
        Approve(Suggest(new("memory", "add", "space", Text: "Invoices go out on Friday."), space));
        Approve(Suggest(new("memory", "add", "agent", Text: "Delegates early.")));

        Assert.Contains("- Writes short.", Read("agents/writer/MEMORY.md"));
        Assert.Contains("- Invoices go out on Friday.", Read("spaces/work/MEMORY.md"));
        Assert.Contains("- Delegates early.", Read("agents/enkidu/MEMORY.md"));
        Assert.Equal(space, _store.Changes.List(ChangeKinds.Memory, null, 2).Single(change => change.Summary.Contains("space")).SpaceId);
    }

    [Fact]
    public void A_document_is_added_and_updated_and_each_is_undone()
    {
        Approve(Suggest(new("knowledge", "add", "career/cv", Text: "Ten years of backend work.", Description: "Work history.")));
        var made = Read("knowledge/career/cv.md");
        Approve(Suggest(new("knowledge", "update", "career/cv", Text: "Twelve years of backend work.")));

        Assert.Contains("Twelve years", Read("knowledge/career/cv.md"));
        Undo();
        Assert.Equal(made, Read("knowledge/career/cv.md"));
        Undo();
        Assert.False(File.Exists(Home("knowledge/career/cv.md")));
    }

    [Fact]
    public void A_skill_of_a_space_is_created_and_edited_in_that_space_and_is_undone()
    {
        var space = MakeSpace();

        Approve(Suggest(new("skill", "create", "tidy", Text: "Sort the files.", Description: "Tidy up."), space));
        Approve(Suggest(new("skill", "edit", "tidy", Text: "Sort the files by date."), space));

        Assert.Contains("Sort the files by date.", Read("spaces/work/skills/tidy/SKILL.md"));
        Undo();
        Assert.Contains("Sort the files.", Read("spaces/work/skills/tidy/SKILL.md"));
        Undo();
        Assert.False(Directory.Exists(Home("spaces/work/skills/tidy")));
    }

    [Fact]
    public void An_agent_and_a_space_have_their_description_and_instructions_edited_and_each_is_undone()
    {
        var writer = MakeAgent();
        var space = MakeSpace();
        var agentBefore = Read("agents/writer/AGENT.md");
        var spaceBefore = Read("spaces/work/SPACE.md");

        Approve(Suggest(new("agent", "edit", AgentId: writer, Text: "Be brief and kind.")));
        Approve(Suggest(new("space", "edit", "work", Description: "Money work."), space));

        Assert.Contains("Be brief and kind.", Read("agents/writer/AGENT.md"));
        Assert.Contains("Money work.", Read("spaces/work/SPACE.md"));
        Undo();
        Undo();
        Assert.Equal((agentBefore, spaceBefore), (Read("agents/writer/AGENT.md"), Read("spaces/work/SPACE.md")));
    }

    [Fact]
    public void An_agent_that_was_renamed_since_is_still_found_by_its_id()
    {
        var writer = MakeAgent();
        var id = Suggest(new("agent", "edit", AgentId: writer, Text: "Be brief and kind."));

        _team.Make(editor => editor.Edit(TeamKind.Agent, "writer", new(Name: "scribe")));

        Assert.Null(_suggestions.Find(id)!.Problem);
        Approve(id);
        Assert.Contains("Be brief and kind.", Read("agents/scribe/AGENT.md"));
    }

    [Fact]
    public void A_suggestion_that_cannot_be_made_is_refused_with_the_reason_and_is_not_listed()
    {
        var refused = new (SuggestedChange Change, string Reason)[]
        {
            (new("memory", "remove", "user", Match: "nothing like this"), "No line"),
            (new("memory", "add", "space", Text: "x"), "no space"),
            (new("skill", "edit", "nothing", Text: "x"), "no skill named nothing"),
            (new("skill", "create", "tidy", Text: "x"), "A description is required"),
            (new("knowledge", "add", "career/cv", Text: "x"), "description"),
            (new("agent", "edit", AgentId: Guid.NewGuid(), Text: "x"), "agent is gone"),
            (new("agent", "edit"), "Say what to change"),
            (new("memory", "add", "user", Text: "two\nlines"), "one line"),
            (new("tools", "add"), "kind must be"),
        };

        foreach (var (change, reason) in refused)
        {
            var thrown = Assert.Throws<TeamException>(() => Suggest(change));
            Assert.Contains(reason, thrown.Message, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Empty(_suggestions.List("waiting", null));
    }

    [Fact]
    public void The_same_change_is_not_suggested_twice_even_in_other_case_and_spacing_and_not_after_a_rejection()
    {
        var first = Suggest(new("memory", "add", "user", Text: "Prefers tea."));

        var again = Assert.Throws<TeamException>(() => Suggest(new("memory", "add", "user", Text: "  prefers   TEA. ")));
        _suggestions.Reject(first, "No.");
        var afterRejection = Assert.Throws<TeamException>(() => Suggest(new("memory", "add", "user", Text: "Prefers tea.")));

        Assert.Equal((ErrorCodes.AlreadyExists, ErrorCodes.AlreadyExists), (again.Code, afterRejection.Code));
        Suggest(new("memory", "add", "user", Text: "Prefers coffee."));
    }

    [Fact]
    public void The_thirty_first_waiting_suggestion_is_refused_until_one_is_answered()
    {
        var ids = Enumerable.Range(0, Suggestions.MostWaiting).Select(number => Suggest(new("memory", "add", "user", Text: $"Fact {number}."))).ToList();

        var full = Assert.Throws<TeamException>(() => Suggest(new("memory", "add", "user", Text: "One more.")));
        _suggestions.Reject(ids[0], null);
        Suggest(new("memory", "add", "user", Text: "One more."));

        Assert.Contains("30 suggestions are already waiting", full.Message);
    }

    [Fact]
    public void A_diff_that_changed_since_it_was_shown_is_refused_with_the_new_one_and_nothing_is_written()
    {
        var id = Suggest(new("memory", "add", "user", Text: "Prefers tea."));
        var seen = _suggestions.Find(id)!.Shown!;
        File.AppendAllText(Home("USER.md"), "- Likes walks.\n");
        var userNow = Read("USER.md");

        var changed = Assert.Throws<TeamException>(() => _suggestions.Approve(id, seen));

        Assert.Equal(ErrorCodes.SuggestionChanged, changed.Code);
        Assert.Contains("It now reads", changed.Message);
        Assert.Equal(userNow, Read("USER.md"));
        Assert.Equal("waiting", _suggestions.Find(id)!.Status);
        Approve(id);
        Assert.Contains("- Prefers tea.", Read("USER.md"));
    }

    [Fact]
    public void A_suggestion_that_no_longer_fits_the_files_is_listed_with_why_and_cannot_be_approved_until_it_is_edited()
    {
        Approve(Suggest(new("knowledge", "add", "career/cv", Text: "Ten years.", Description: "Work.")));
        var id = Suggest(new("knowledge", "update", "career/cv", Text: "Twelve years."));
        _team.Make(editor => editor.Create(TeamKind.Skill, "tidy", new(Description: "Tidy.", Instructions: "Sort.")));
        File.Move(Home("knowledge/career/cv.md"), Home("knowledge/cv.md"));

        var listed = _suggestions.List("waiting", null).Single();

        Assert.Equal(id, listed.Id);
        Assert.NotNull(listed.Problem);
        Assert.Null(listed.Shown);
        Assert.Throws<TeamException>(() => _suggestions.Approve(id, "anything"));
        var edited = _suggestions.Edit(id, null, "Work history.");
        Assert.Equal("Work history.", edited.Description);
    }

    [Fact]
    public void An_edited_suggestion_shows_the_new_text_and_is_approved_with_the_new_diff()
    {
        var id = Suggest(new("memory", "add", "user", Text: "Prefers tea."));
        var first = _suggestions.Find(id)!.Shown;

        var edited = _suggestions.Edit(id, "Prefers green tea.", null);

        Assert.NotEqual(first, edited.Shown);
        Assert.Throws<TeamException>(() => _suggestions.Approve(id, first!));
        Approve(id);
        Assert.Contains("- Prefers green tea.", Read("USER.md"));
        Assert.DoesNotContain("- Prefers tea.", Read("USER.md"));
    }

    [Fact]
    public void Two_approvals_at_once_apply_the_change_once()
    {
        var id = Suggest(new("memory", "add", "user", Text: "Prefers tea."));
        var shown = _suggestions.Find(id)!.Shown!;
        var results = new string?[8];

        Parallel.For(0, results.Length, number =>
        {
            try
            {
                _suggestions.Approve(id, shown);
            }
            catch (TeamException refused)
            {
                results[number] = refused.Code;
            }
        });

        Assert.Equal(results.Length - 1, results.Count(code => code == ErrorCodes.SuggestionDecided));
        Assert.Single(Read("USER.md").Split('\n'), line => line == "- Prefers tea.");
        Assert.Single(_store.Changes.List(ChangeKinds.Memory, null, 10));
    }

    [Fact]
    public void An_answered_suggestion_is_not_answered_again_and_an_unknown_one_is_not_found()
    {
        var applied = Suggest(new("memory", "add", "user", Text: "Prefers tea."));
        var rejected = Suggest(new("memory", "add", "user", Text: "Prefers coffee."));
        Approve(applied);
        _suggestions.Reject(rejected, "Not true.");

        Assert.Equal(ErrorCodes.SuggestionDecided, Assert.Throws<TeamException>(() => _suggestions.Reject(applied, null)).Code);
        Assert.Equal(ErrorCodes.SuggestionDecided, Assert.Throws<TeamException>(() => _suggestions.Approve(rejected, "x")).Code);
        Assert.Equal(ErrorCodes.SuggestionDecided, Assert.Throws<TeamException>(() => _suggestions.Edit(rejected, "x", null)).Code);
        Assert.Equal(ErrorCodes.NotFound, Assert.Throws<TeamException>(() => _suggestions.Reject(Guid.NewGuid(), null)).Code);
        Assert.Empty(_suggestions.List("waiting", null));
        Assert.Equal(("Not true.", "rejected"), (_suggestions.List("rejected", null).Single().Note, _suggestions.List("rejected", null).Single().Status));
        Assert.NotNull(_suggestions.List("applied", null).Single().ChangeId);
    }

    [Fact]
    public void A_suggestion_names_the_chat_it_came_from_and_the_change_it_makes_is_recorded_for_that_chat()
    {
        var chat = _store.Conversations.Create(spaceId: null, workingDirectory: null, agentId: null, title: "Tea talk").Id;

        var id = Suggest(new("memory", "add", "user", Text: "Prefers tea."), chat: chat);
        var listed = _suggestions.Find(id)!;
        Approve(id);

        Assert.Equal((chat, "Tea talk"), (listed.ConversationId, listed.ConversationTitle));
        Assert.Equal(chat, _store.Changes.List(null, null, 1)[0].ConversationId);
        Assert.Equal(DeleteOutcome.Deleted, _store.Library.Delete(chat));
        Assert.Null(_suggestions.Find(id)!.ConversationId);
    }

    [Fact]
    public void The_list_is_by_status_and_space_with_the_oldest_waiting_first()
    {
        var space = MakeSpace();
        var first = Suggest(new("memory", "add", "user", Text: "One."));
        var inSpace = Suggest(new("memory", "add", "space", Text: "Two."), space);
        var third = Suggest(new("memory", "add", "user", Text: "Three."));

        Assert.Equal([first, inSpace, third], _suggestions.List("waiting", null).Select(info => info.Id));
        Assert.Equal([inSpace], _suggestions.List("waiting", space).Select(info => info.Id));
        Assert.Equal("work", _suggestions.Find(inSpace)!.Space);
    }

    [Fact]
    public void What_waits_or_was_rejected_about_the_same_place_is_listed_and_what_was_applied_or_is_elsewhere_is_not()
    {
        var work = MakeSpace();
        var other = MakeSpace("home");
        Guid Add(string subject, string text, string target, Guid? space = null) =>
            _suggestions.Add(new("memory", "add", target, Text: text), subject, "r", space, default).Id;
        IReadOnlyList<AlikeSuggestion> AlikeTo(string target, Guid? space = null) => Assert.Throws<AlikeSuggestionsException>(() =>
            _suggestions.Add(new("memory", "add", target, Text: "Six."), "Six", "r", space, default, beside: false)).Alike;
        var waiting = Add("Global waiting", "One.", "user");
        var rejected = Add("Global rejected", "Two.", "user");
        var applied = Add("Global applied", "Three.", "user");
        Add("Work fact", "Four.", "space", work);
        Add("Home fact", "Five.", "space", other);
        _suggestions.Reject(rejected, "No thanks");
        Approve(applied);

        Assert.Equal(
            [new AlikeSuggestion(rejected, "rejected", "Global rejected", "Two.", "No thanks"), new AlikeSuggestion(waiting, "waiting", "Global waiting", "One.", null)],
            AlikeTo("user"));
        Assert.Equal(["Work fact"], AlikeTo("space", work).Select(one => one.Subject));
    }

    [Fact]
    public void Every_waiting_one_is_listed_and_only_the_twenty_newest_that_were_rejected()
    {
        Guid Add(int number) => _suggestions.Add(new("memory", "add", "user", Text: $"Fact {number}."), $"Subject {number}", "r", null, default).Id;
        Add(0);
        foreach (var number in Enumerable.Range(1, 25))
        {
            _suggestions.Reject(Add(number), null);
        }

        var alike = Assert.Throws<AlikeSuggestionsException>(() =>
            _suggestions.Add(new("memory", "add", "user", Text: "More."), "More", "r", null, default, beside: false)).Alike;

        Assert.Equal(["Subject 0"], alike.Where(one => one.Status == "waiting").Select(one => one.Subject));
        Assert.Equal(Enumerable.Range(6, 20).Reverse().Select(number => $"Subject {number}"), alike.Where(one => one.Status == "rejected").Select(one => one.Subject));
    }
}
