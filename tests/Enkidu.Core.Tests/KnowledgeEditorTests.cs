using Enkidu.Contracts;
using Enkidu.Core.Changes;
using Enkidu.Core.Knowledge;

namespace Enkidu.Core.Tests;

public sealed class KnowledgeEditorTests : IDisposable
{
    private readonly TemporaryStore _home = new();
    private readonly KnowledgeEditor _editor;

    public KnowledgeEditorTests() => _editor = new KnowledgeEditor(_home.Paths, new Stopped(), _home.Changes);

    public void Dispose() => _home.Dispose();

    [Fact]
    public void A_document_is_written_with_its_description_and_the_day_and_is_read_back_with_the_folders_made_for_it()
    {
        var said = Add(null, "career/cv", "  Work\nhistory.  ", "\r\n  Ten years.\r\nMore.  \r\n");

        var document = Assert.Single(KnowledgeLibrary.Scan(_home.Paths).Documents);
        Assert.Equal(("career/cv", "Work history.", "2026-01-02", "Ten years.\nMore."), (document.Path, document.Description, document.Updated, document.Body));
        Assert.Equal("Added the document career/cv to the knowledge that works everywhere. It holds 16 of the 4000 characters it may.", said);
        Assert.Empty(Directory.GetFiles(Path.Combine(_home.Paths.KnowledgeDirectory, "career"), "*.tmp"));
    }

    [Fact]
    public void A_description_that_yaml_would_misread_is_still_read_back_as_written()
    {
        Add(null, "note", "yes: \"no\" # not a comment", "Body.");

        Assert.Equal("yes: \"no\" # not a comment", Assert.Single(KnowledgeLibrary.Scan(_home.Paths).Documents).Description);
    }

    [Theory]
    [InlineData("CAREER/cv")]
    [InlineData("career/my cv")]
    [InlineData("career/../cv")]
    [InlineData("../cv")]
    [InlineData("/")]
    [InlineData("")]
    [InlineData("a/b/c/d/e")]
    [InlineData("removed/cv")]
    public void A_path_that_is_not_folders_and_a_name_within_the_limits_is_refused(string path)
    {
        var refused = Assert.Throws<KnowledgeException>(() => _editor.Add(null, path, "d", "Text."));

        Assert.Equal(ErrorCodes.InvalidRequest, refused.Code);
        Assert.Empty(KnowledgeLibrary.Scan(_home.Paths).Documents);
        Assert.False(Directory.Exists(_home.Paths.KnowledgeDirectory));
    }

    [Theory]
    [InlineData("career/cv.md")]
    [InlineData("\\career\\cv")]
    [InlineData(" /career/cv/ ")]
    public void A_path_may_end_in_the_extension_or_use_backslashes_and_is_the_same_document(string path)
    {
        Add(null, path, "d", "Text.");

        Assert.Equal("career/cv", Assert.Single(KnowledgeLibrary.Scan(_home.Paths).Documents).Path);
    }

    [Fact]
    public void A_document_three_folders_deep_is_allowed_and_one_named_removed_at_the_top_is_a_name_and_not_a_folder()
    {
        Add(null, "a/b/c/deep", "d", "Text.");
        Add(null, "removed", "d", "A document, not the folder.");

        Assert.Equal(["a/b/c/deep", "removed"], KnowledgeLibrary.Scan(_home.Paths).Documents.Select(document => document.Path));
    }

    [Theory]
    [InlineData("", "Text.", "has no description")]
    [InlineData("   ", "Text.", "has no description")]
    [InlineData("d", "   ", "holds no text")]
    public void A_new_document_needs_a_description_and_text(string description, string text, string reason)
    {
        var refused = Assert.Throws<KnowledgeException>(() => _editor.Add(null, "note", description, text));

        Assert.Equal(ErrorCodes.InvalidRequest, refused.Code);
        Assert.Contains(reason, refused.Message);
        Assert.False(File.Exists(Path.Combine(_home.Paths.KnowledgeDirectory, "note.md")));
    }

    [Fact]
    public void A_description_over_the_limit_is_refused()
    {
        var refused = Assert.Throws<KnowledgeException>(() => _editor.Add(null, "note", new string('x', 1025), "Text."));

        Assert.Contains("longer than 1024", refused.Message);
    }

    [Theory]
    [InlineData(4000, true)]
    [InlineData(4001, false)]
    public void A_new_document_may_hold_four_thousand_characters_and_no_more(int length, bool written)
    {
        var text = new string('x', length);

        if (written)
        {
            Add(null, "note", "d", text);
            Assert.Equal(length, Assert.Single(KnowledgeLibrary.Scan(_home.Paths).Documents).Body.Length);
        }
        else
        {
            var refused = Assert.Throws<KnowledgeException>(() => _editor.Add(null, "note", "d", text));
            Assert.Contains("4001 characters, and a document may hold 4000", refused.Message);
            Assert.Empty(KnowledgeLibrary.Scan(_home.Paths).Documents);
        }
    }

    [Fact]
    public void A_path_that_has_a_document_is_not_written_over_by_an_add_and_says_to_change_it()
    {
        Add(null, "note", "d", "First.");

        var refused = Assert.Throws<KnowledgeException>(() => _editor.Add(null, "note", "d", "Second."));

        Assert.Equal(ErrorCodes.AlreadyExists, refused.Code);
        Assert.Contains("Change it instead", refused.Message);
        Assert.Equal("First.", Assert.Single(KnowledgeLibrary.Scan(_home.Paths).Documents).Body);
    }

    [Fact]
    public void The_question_for_an_add_shows_the_whole_file_and_what_is_already_in_the_folder()
    {
        Add(null, "career/goals", "d", "Goals.");
        Add(null, "career/old/first-job", "d", "Junior.");

        var summary = _editor.Add(null, "career/cv", "Work history.", "Ten years.").Summary;
        var top = _editor.Add(null, "visa", "d", "Pending.").Summary;

        Assert.StartsWith("Add the document career/cv to the knowledge that works everywhere:\n@@ new file @@\n+ ---\n+ description: Work history.\n+ updated: 2026-01-02\n+ ---\n+ \n+ Ten years.", summary);
        Assert.EndsWith("The folder career holds: old/, goals.", summary);
        Assert.EndsWith("The top level holds: career/.", top);
        Assert.EndsWith("The folder career/old holds: first-job.", _editor.Add(null, "career/old/new", "d", "t").Summary);
        Assert.EndsWith("The folder nothing holds no documents yet.", _editor.Add(null, "nothing/new", "d", "t").Summary);
    }

    [Theory]
    [InlineData(20, "")]
    [InlineData(21, ", and 1 more")]
    public void The_question_for_an_add_names_at_most_twenty_documents_of_the_folder(int count, string more)
    {
        for (var number = 1; number <= count; number++)
        {
            Add(null, $"notes/n{number:00}", "d", "Text.");
        }

        var summary = _editor.Add(null, "notes/new", "d", "Text.").Summary;

        Assert.EndsWith($"n20{more}.", summary);
        Assert.DoesNotContain("n21,", summary);
    }

    [Fact]
    public void A_space_has_its_own_documents_and_the_question_says_when_one_takes_the_place_of_a_global_one()
    {
        Add(null, "career/cv", "General.", "Global.");

        var summary = _editor.Add("hunt", "career/cv", "For the hunt.", "Space.").Summary;
        Add("hunt", "career/cv", "For the hunt.", "Space.");

        Assert.StartsWith("Add the document career/cv to the knowledge of the space hunt:", summary);
        Assert.EndsWith("In this space it takes the place of the document of the same path that works everywhere.", summary);
        Assert.Equal("Global.", Assert.Single(KnowledgeLibrary.Scan(_home.Paths).Documents).Body);
        Assert.Equal("Space.", Assert.Single(KnowledgeLibrary.Scan(_home.Paths, "hunt").Documents).Body);
        Assert.True(File.Exists(Path.Combine(_home.Paths.SpacesDirectory, "hunt", "knowledge", "career", "cv.md")));
    }

    [Fact]
    public void A_change_replaces_what_it_names_keeps_the_rest_and_stamps_the_day()
    {
        Write("career/cv", "---\ndescription: Old.\nupdated: 2025-05-05\ntags: [a, b]\n---\n\nOld text.\n");

        Update("career/cv", description: "New.", text: null);
        var described = Assert.Single(KnowledgeLibrary.Scan(_home.Paths).Documents);
        Update("career/cv", description: null, text: "New text.");
        var written = Assert.Single(KnowledgeLibrary.Scan(_home.Paths).Documents);

        Assert.Equal(("New.", "Old text.", "2026-01-02"), (described.Description, described.Body, described.Updated));
        Assert.Equal(("New.", "New text."), (written.Description, written.Body));
        Assert.Contains("tags: [a, b]", File.ReadAllText(FileOf("career/cv")));
    }

    [Fact]
    public void A_change_keeps_the_line_endings_of_the_file()
    {
        Write("note", "---\r\ndescription: d\r\n---\r\n\r\nOld.\r\n");

        Update("note", description: null, text: "One.\nTwo.");

        var text = File.ReadAllText(FileOf("note"));
        Assert.DoesNotContain("\n", text.Replace("\r\n", ""));
        Assert.EndsWith("One.\r\nTwo.\r\n", text);
    }

    [Fact]
    public void A_change_that_changes_nothing_or_names_nothing_is_refused_and_leaves_the_day_alone()
    {
        Write("note", "---\ndescription: d\nupdated: 2025-05-05\n---\nText.");

        var same = Assert.Throws<KnowledgeException>(() => _editor.Update(null, "note", " d ", "Text. \n"));
        var nothing = Assert.Throws<KnowledgeException>(() => _editor.Update(null, "note", null, null));

        Assert.Contains("already", same.Message);
        Assert.Contains("Say what to change", nothing.Message);
        Assert.Equal("2025-05-05", Assert.Single(KnowledgeLibrary.Scan(_home.Paths).Documents).Updated);
    }

    [Fact]
    public void The_question_for_a_change_shows_the_lines_that_change()
    {
        Write("note", "---\ndescription: d\n---\n\nOne.\nTwo.\nThree.\n");

        var summary = _editor.Update(null, "note", null, "One.\nTwo, changed.\nThree.").Summary;

        Assert.StartsWith("Change the document note of the knowledge that works everywhere:\n", summary);
        Assert.Contains("\n- Two.\n", summary);
        Assert.Contains("\n+ Two, changed.", summary);
        Assert.Contains("\n+ updated: 2026-01-02\n", summary);
    }

    [Fact]
    public void A_document_over_the_limit_may_be_made_shorter_but_not_longer()
    {
        Write("long", $"---\ndescription: d\n---\n{new string('x', 5000)}");

        var longer = Assert.Throws<KnowledgeException>(() => _editor.Update(null, "long", null, new string('y', 5001)));
        Update("long", description: null, text: new string('y', 5000));
        var same = Assert.Single(KnowledgeLibrary.Scan(_home.Paths).Documents).Body.Length;
        Update("long", description: null, text: new string('z', 4500));

        Assert.Contains("5001 characters", longer.Message);
        Assert.Equal(5000, same);
        Assert.Equal(4500, Assert.Single(KnowledgeLibrary.Scan(_home.Paths).Documents).Body.Length);
    }

    [Fact]
    public void A_document_that_is_left_out_of_the_knowledge_is_not_changed_here()
    {
        Write("broken", "no front matter");

        var refused = Assert.Throws<KnowledgeException>(() => _editor.Update(null, "broken", "d", null));

        Assert.Contains("left out of the knowledge", refused.Message);
        Assert.Equal("no front matter", File.ReadAllText(FileOf("broken")));
    }

    [Fact]
    public void A_document_that_is_not_there_is_not_found_in_the_layer_asked_for()
    {
        Add(null, "note", "d", "Text.");

        var update = Assert.Throws<KnowledgeException>(() => _editor.Update("hunt", "note", "e", null));
        var move = Assert.Throws<KnowledgeException>(() => _editor.Move(null, "none", "other"));
        var retire = Assert.Throws<KnowledgeException>(() => _editor.Retire("hunt", "note"));

        Assert.All([update, move, retire], refused => Assert.Equal(ErrorCodes.NotFound, refused.Code));
        Assert.Contains("There is no document note in the knowledge of the space hunt.", update.Message);
    }

    [Fact]
    public void A_move_gives_the_document_another_path_keeps_its_day_and_takes_away_the_folders_it_empties()
    {
        Write("career/old/first-job", "---\ndescription: d\nupdated: 2025-05-05\n---\nJunior.");
        Write("career/cv", "---\ndescription: d\n---\nCV.");

        var said = Move("career/old/first-job", "history/first-job");

        Assert.Equal("Moved the document career/old/first-job of the knowledge that works everywhere to history/first-job.", said);
        Assert.Equal(["career/cv", "history/first-job"], KnowledgeLibrary.Scan(_home.Paths).Documents.Select(document => document.Path));
        Assert.Equal("2025-05-05", KnowledgeLibrary.Scan(_home.Paths).Documents.Single(document => document.Path == "history/first-job").Updated);
        Assert.False(Directory.Exists(Path.Combine(_home.Paths.KnowledgeDirectory, "career", "old")));
        Assert.True(Directory.Exists(Path.Combine(_home.Paths.KnowledgeDirectory, "career")));
    }

    [Fact]
    public void A_move_does_not_take_the_place_of_a_document_and_does_not_move_nothing()
    {
        Add(null, "a", "d", "A.");
        Add(null, "b", "d", "B.");

        var taken = Assert.Throws<KnowledgeException>(() => _editor.Move(null, "a", "b"));
        var same = Assert.Throws<KnowledgeException>(() => _editor.Move(null, "a", "a.md"));
        var invalid = Assert.Throws<KnowledgeException>(() => _editor.Move(null, "a", "Bad Name"));

        Assert.Equal(ErrorCodes.AlreadyExists, taken.Code);
        Assert.Contains("where it is already", same.Message);
        Assert.Equal(ErrorCodes.InvalidRequest, invalid.Code);
        Assert.Equal(["A.", "B."], KnowledgeLibrary.Scan(_home.Paths).Documents.Select(document => document.Body));
    }

    [Fact]
    public void A_retired_document_is_kept_in_removed_with_the_time_and_is_no_longer_read()
    {
        Add(null, "career/cv", "d", "Ten years.");

        var said = Retire(null, "career/cv");

        Assert.Empty(KnowledgeLibrary.Scan(_home.Paths).Documents);
        Assert.Empty(KnowledgeLibrary.Scan(_home.Paths).Problems);
        var kept = Path.Combine(_home.Paths.KnowledgeDirectory, "removed", "career", "cv-20260102-030405.md");
        Assert.Contains("Ten years.", File.ReadAllText(kept));
        Assert.Equal("Retired the document career/cv of the knowledge that works everywhere. It is now knowledge/removed/career/cv-20260102-030405.md.", said);
        Assert.False(Directory.Exists(Path.Combine(_home.Paths.KnowledgeDirectory, "career")));
    }

    [Fact]
    public void A_document_retired_twice_in_one_second_does_not_take_the_place_of_the_first_and_a_space_keeps_its_own()
    {
        Add(null, "note", "d", "First.");
        Retire(null, "note");
        Add(null, "note", "d", "Second.");
        Retire(null, "note");
        Add("hunt", "note", "d", "Space.");
        Retire("hunt", "note");

        var removed = Path.Combine(_home.Paths.KnowledgeDirectory, "removed");
        Assert.Equal(["note-20260102-030405-2.md", "note-20260102-030405.md"], Directory.GetFiles(removed).Select(Path.GetFileName).Order());
        Assert.Contains("First.", File.ReadAllText(Path.Combine(removed, "note-20260102-030405.md")));
        Assert.Contains("Second.", File.ReadAllText(Path.Combine(removed, "note-20260102-030405-2.md")));
        Assert.Single(Directory.GetFiles(Path.Combine(_home.Paths.SpacesDirectory, "hunt", "knowledge", "removed")));
    }

    [Fact]
    public void An_agent_limited_to_some_knowledge_may_write_only_there_and_may_not_move_out_of_it()
    {
        string[] allowed = ["career"];
        Write("career/cv", "---\ndescription: d\n---\nCV.");
        Write("health/diet", "---\ndescription: d\n---\nDiet.");

        _editor.Make(editor => editor.Add(null, "career/goals", "d", "Goals.", allowed));
        _editor.Make(editor => editor.Update(null, "career/cv", "e", null, allowed));
        _editor.Make(editor => editor.Move(null, "career/goals", "career/aims", allowed));
        var refused = new Func<HomePlan>[]
        {
            () => _editor.Add(null, "health/new", "d", "Text.", allowed),
            () => _editor.Update(null, "health/diet", "e", null, allowed),
            () => _editor.Move(null, "career/cv", "health/cv", allowed),
            () => _editor.Move(null, "health/diet", "career/diet", allowed),
            () => _editor.Retire(null, "health/diet", allowed),
        };

        Assert.All(refused, plan => Assert.Contains("may use only career", Assert.Throws<KnowledgeException>(plan).Message));
        Assert.Equal(["career/aims", "career/cv", "health/diet"], KnowledgeLibrary.Scan(_home.Paths).Documents.Select(document => document.Path));
    }

    [Fact]
    public void A_path_through_a_link_is_refused_so_that_nothing_is_written_outside_the_knowledge()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs more rights on Windows.");
        var outside = Directory.CreateDirectory(Path.Combine(_home.Paths.Home, "elsewhere")).FullName;
        Directory.CreateDirectory(_home.Paths.KnowledgeDirectory);
        Directory.CreateSymbolicLink(Path.Combine(_home.Paths.KnowledgeDirectory, "linked"), outside);
        File.WriteAllText(Path.Combine(outside, "doc.md"), "---\ndescription: d\n---\nText.");
        File.CreateSymbolicLink(Path.Combine(_home.Paths.KnowledgeDirectory, "file.md"), Path.Combine(outside, "doc.md"));

        var viaFolder = Assert.Throws<KnowledgeException>(() => _editor.Add(null, "linked/new", "d", "Text."));
        var viaFile = Assert.Throws<KnowledgeException>(() => _editor.Update(null, "file", "e", null));

        Assert.All([viaFolder, viaFile], refused => Assert.Contains("goes through a link", refused.Message));
        Assert.Equal(["doc.md"], Directory.GetFiles(outside).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Two_adds_of_one_path_at_once_write_one_and_refuse_the_other()
    {
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 8).Select(number => Task.Run(() =>
        {
            try
            {
                _editor.Make(editor => editor.Add(null, "note", "d", $"Writer {number}."));
                return true;
            }
            catch (KnowledgeException refused) when (refused.Code == ErrorCodes.AlreadyExists)
            {
                return false;
            }
        })));

        Assert.Single(outcomes, wrote => wrote);
        Assert.Single(KnowledgeLibrary.Scan(_home.Paths).Documents);
    }

    private string Add(string? space, string path, string description, string text) =>
        _editor.Make(editor => editor.Add(space, path, description, text));

    private string Retire(string? space, string path) => _editor.Make(editor => editor.Retire(space, path));

    private string Move(string path, string to) => _editor.Make(editor => editor.Move(null, path, to));

    private void Update(string path, string? description, string? text) =>
        _editor.Make(editor => editor.Update(null, path, description, text));

    private string FileOf(string path) => Path.Combine(_home.Paths.KnowledgeDirectory, $"{path}.md");

    private void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileOf(path))!);
        File.WriteAllText(FileOf(path), content);
    }

    private sealed class Stopped : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
