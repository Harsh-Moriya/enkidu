using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Files;
using Enkidu.Core.Spaces;
using Enkidu.Core.Tasks;

namespace Enkidu.Core.Tests;

public sealed class FileCatalogTests : IDisposable
{
    private readonly TemporaryStore _store = new();
    private readonly FileCatalog _catalog;
    private readonly List<Exception> _failures = [];

    public FileCatalogTests() => _catalog = new FileCatalog(_store.Paths, _store.Database, TimeProvider.System, _failures.Add);

    public void Dispose()
    {
        Assert.Empty(_failures);
        _store.Dispose();
    }

    // ##### What a write records #####

    [Fact]
    public void A_file_a_tool_wrote_is_recorded_with_the_chat_the_agent_and_the_run_behind_it()
    {
        var agent = Guid.CreateVersion7();
        var chat = _store.Conversations.Create(null, Folder("report"), agent, "The Q3 report").Id;
        var (runId, taskId) = StartRun(chat);

        var path = Put(Path.Combine("files", "report", "q3.md"), "# Q3\n");
        _catalog.Record(path, chat);

        var file = Assert.Single(_catalog.List(new FileFilter()));
        Assert.Equal("files/report/q3.md", file.Path);
        Assert.Equal("q3.md", file.Name);
        Assert.Equal("text/markdown", file.MediaType);
        Assert.Equal(5, file.SizeBytes);
        Assert.Equal(FileStates.Present, file.State);
        Assert.Equal((chat, "The Q3 report"), (file.ConversationId, file.ConversationTitle));
        Assert.Equal(agent, file.AgentId);
        Assert.Equal(runId, file.RunId);
        Assert.Equal(taskId, file.TaskId);
        Assert.Null(file.SpaceId);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData("# Q3\n"u8)), file.Sha256);
    }

    [Fact]
    public void Writing_a_file_again_updates_its_row_and_credits_the_chat_that_wrote_it_last()
    {
        var first = _store.Conversations.Create(null, Folder("x")).Id;
        var second = _store.Conversations.Create(null, Folder("x")).Id;
        var path = Put("files/x/a.txt", "one");
        _catalog.Record(path, first);
        var before = Assert.Single(_catalog.List(new FileFilter()));

        File.WriteAllText(path, "two two");
        _catalog.Record(path, second);

        var after = Assert.Single(_catalog.List(new FileFilter()));
        Assert.Equal(before.Id, after.Id);
        Assert.Equal(7, after.SizeBytes);
        Assert.NotEqual(before.Sha256, after.Sha256);
        Assert.Equal(second, after.ConversationId);
        Assert.Equal(before.CreatedAt, after.CreatedAt);
    }

    [Fact]
    public void Writing_the_same_content_again_in_another_chat_still_credits_that_chat()
    {
        var first = _store.Conversations.Create(null, Folder("x")).Id;
        var second = _store.Conversations.Create(null, Folder("x")).Id;
        var path = Put("files/x/a.txt", "same");
        _catalog.Record(path, first);

        _catalog.Record(path, second);

        Assert.Equal(second, Assert.Single(_catalog.List(new FileFilter())).ConversationId);
    }

    [Fact]
    public void A_file_outside_the_files_folders_or_in_removed_is_not_recorded()
    {
        var chat = _store.Conversations.Create(null).Id;
        var elsewhere = Path.Combine(_store.Paths.Home, "knowledge", "a.md");
        Directory.CreateDirectory(Path.GetDirectoryName(elsewhere)!);
        File.WriteAllText(elsewhere, "x");

        _catalog.Record(elsewhere, chat);
        _catalog.Record(Put("files/removed/old.txt", "x"), chat);
        _catalog.Record(Path.Combine(Path.GetTempPath(), "not-in-home.txt"), chat);

        Assert.Empty(_catalog.List(new FileFilter(State: FileStates.Removed)));
        Assert.Empty(_catalog.List(new FileFilter()));
    }

    [Fact]
    public void A_file_in_a_space_belongs_to_that_space()
    {
        var spaceId = Space("billing");
        var chat = _store.Conversations.Create(spaceId, Path.Combine(_store.Paths.SpacesDirectory, "billing", "files")).Id;

        _catalog.Record(Put("spaces/billing/files/inv.csv", "a,b\n"), chat);

        var file = Assert.Single(_catalog.List(new FileFilter(SpaceId: spaceId)));
        Assert.Equal("billing", file.Space);
        Assert.Equal("text/csv", file.MediaType);
        Assert.Empty(_catalog.List(new FileFilter(SpaceId: Guid.CreateVersion7())));
    }

    // ##### Looking at the folders #####

    [Fact]
    public void Looking_at_the_folders_adds_a_file_nobody_recorded_with_no_chat_credited()
    {
        Put("files/notes/hand.txt", "put here by hand");
        Put("spaces/billing/files/b.txt", "b");
        Space("billing");

        var files = _catalog.List(new FileFilter());

        Assert.Equal(["files/notes/hand.txt", "spaces/billing/files/b.txt"], files.Select(file => file.Path).Order());
        Assert.All(files, file => Assert.Null(file.ConversationId));
        Assert.All(files, file => Assert.Equal(FileStates.Present, file.State));
        Assert.Equal("billing", files.Single(file => file.Name == "b.txt").Space);
    }

    // The README has the browser keep its page captures and logs in such a folder, so that they stay out of the list.
    [Fact]
    public void On_Linux_what_is_in_a_folder_whose_name_starts_with_a_dot_is_left_out_of_the_list()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "A dot hides a folder on Linux only.");
        var chat = _store.Conversations.Create(null, _store.Paths.FilesDirectory).Id;
        _store.Conversations.PostMessage(chat, "Look it up.");
        Put("files/.browser/page.png", "png");

        _catalog.ReconcileChat(chat);
        _catalog.Reconcile();

        Assert.Empty(_catalog.List(new FileFilter()));
    }

    [Fact]
    public void A_space_made_after_its_files_were_first_seen_takes_them_as_its_own()
    {
        Put("spaces/billing/files/b.txt", "b");
        Assert.Null(Assert.Single(_catalog.List(new FileFilter())).Space);

        var id = Space("billing");

        var file = Assert.Single(_catalog.List(new FileFilter()));
        Assert.Equal(("billing", id), (file.Space, file.SpaceId));
    }

    [Fact]
    public void A_changed_file_gets_a_new_size_and_hash_and_a_gone_file_is_marked_missing_and_found_again()
    {
        var path = Put("files/a.txt", "one");
        var gone = Put("files/b.txt", "b");
        _catalog.Reconcile();
        var first = _catalog.List(new FileFilter()).Single(file => file.Name == "a.txt");

        File.WriteAllText(path, "changed content");
        File.Delete(gone);
        _catalog.Reconcile();

        var changed = _catalog.List(new FileFilter()).Single(file => file.Name == "a.txt");
        Assert.Equal(15, changed.SizeBytes);
        Assert.NotEqual(first.Sha256, changed.Sha256);
        Assert.Equal(FileStates.Missing, _catalog.List(new FileFilter()).Single(file => file.Name == "b.txt").State);
        Assert.Equal(["b.txt"], _catalog.List(new FileFilter(State: FileStates.Missing)).Select(file => file.Name));

        File.WriteAllText(gone, "back");
        Assert.Equal(FileStates.Present, _catalog.List(new FileFilter()).Single(file => file.Name == "b.txt").State);
    }

    [Fact]
    public void A_file_of_the_same_size_that_is_changed_is_noticed_by_its_hash()
    {
        var path = Put("files/a.txt", "aaaa");
        _catalog.Reconcile();
        var before = Assert.Single(_catalog.List(new FileFilter()));

        File.WriteAllText(path, "bbbb");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));
        _catalog.Reconcile();

        Assert.NotEqual(before.Sha256, Assert.Single(_catalog.List(new FileFilter())).Sha256);
    }

    [Fact]
    public void A_file_a_listing_found_while_the_chat_worked_is_credited_to_it_when_its_turn_ends_and_an_older_one_is_not()
    {
        var folder = Folder("job");
        var old = Put("files/job/old.txt", "put here by hand");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(-1));
        var chat = _store.Conversations.Create(null, folder).Id;
        _store.Conversations.PostMessage(chat, "Make it.");
        Put("files/job/made.txt", "made by a command");

        // Someone listing the files while the turn runs finds both, and can credit neither.
        Assert.All(_catalog.List(new FileFilter()), file => Assert.Null(file.ConversationId));
        _catalog.ReconcileChat(chat);

        var byName = _catalog.List(new FileFilter()).ToDictionary(file => file.Name);
        Assert.Equal(chat, byName["made.txt"].ConversationId);
        Assert.Null(byName["old.txt"].ConversationId);
    }

    [Fact]
    public void A_file_the_user_sent_for_a_turn_is_not_credited_to_the_chat_as_its_work()
    {
        var folder = Folder("job");
        var chat = _store.Conversations.Create(null, folder).Id;
        Put("files/job/received/notes.txt", "sent with the message");
        _store.Conversations.PostMessage(chat, "Read it.");
        Put("files/job/made.txt", "made in the turn");

        _catalog.ReconcileChat(chat);

        var byName = _catalog.List(new FileFilter()).ToDictionary(file => file.Name);
        Assert.Equal(chat, byName["made.txt"].ConversationId);
        Assert.Null(byName["notes.txt"].ConversationId);
    }

    // A file system dates a file by a clock that moves in steps, so a file made as a turn begins can read as older than the turn.
    [Fact]
    public void A_file_dated_a_step_of_the_file_systems_clock_before_the_turn_is_still_credited_to_it()
    {
        var folder = Folder("job");
        var chat = _store.Conversations.Create(null, folder).Id;
        _store.Conversations.PostMessage(chat, "Make it.");
        var began = TurnBegan(chat);
        File.SetLastWriteTimeUtc(Put("files/job/made.txt", "made as the turn began"), began.AddMilliseconds(-20));
        File.SetLastWriteTimeUtc(Put("files/job/older.txt", "put here before it"), began.AddSeconds(-1));
        _catalog.Reconcile();

        _catalog.ReconcileChat(chat);

        var byName = _catalog.List(new FileFilter()).ToDictionary(file => file.Name);
        Assert.Equal(chat, byName["made.txt"].ConversationId);
        Assert.Null(byName["older.txt"].ConversationId);
    }

    private DateTime TurnBegan(Guid chat)
    {
        using var connection = _store.Database.Open();
        var began = connection.ExecuteScalar<string>("SELECT created_at FROM turns WHERE conversation_id = @chat", new { chat });
        return DateTimeOffset.Parse(began!, CultureInfo.InvariantCulture).UtcDateTime;
    }

    [Fact]
    public void A_look_that_fails_is_reported_and_does_not_throw_into_the_turn_it_follows()
    {
        var chat = _store.Conversations.Create(null, Path.Combine(_store.Paths.FilesDirectory, "a\0b")).Id;
        _store.Conversations.PostMessage(chat, "Hello.");

        _catalog.ReconcileChat(chat);

        Assert.NotEmpty(_failures);
        _failures.Clear();
    }

    [Fact]
    public void Looking_at_a_chats_folder_credits_it_with_what_is_new_or_changed_and_leaves_the_rest_alone()
    {
        var folder = Folder("job");
        var first = _store.Conversations.Create(null, folder).Id;
        var second = _store.Conversations.Create(null, folder).Id;
        _store.Conversations.PostMessage(first, "Make files.");
        var kept = Put("files/job/kept.txt", "kept");
        Put("files/job/shared.txt", "v1");
        _catalog.ReconcileChat(first);

        _store.Conversations.PostMessage(second, "Change them.");
        File.WriteAllText(Path.Combine(folder, "shared.txt"), "v2 by the second chat");
        Put("files/job/new.txt", "second made this");
        _catalog.ReconcileChat(second);

        var byName = _catalog.List(new FileFilter()).ToDictionary(file => file.Name);
        Assert.Equal(first, byName["kept.txt"].ConversationId);
        Assert.Equal(second, byName["shared.txt"].ConversationId);
        Assert.Equal(second, byName["new.txt"].ConversationId);
        Assert.True(File.Exists(kept));
    }

    [Fact]
    public void Looking_at_a_chat_whose_folder_is_not_a_files_folder_records_nothing()
    {
        var folder = Path.Combine(_store.Paths.Home, "code");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "program.cs"), "x");
        var chat = _store.Conversations.Create(null, folder).Id;
        var outside = Directory.CreateTempSubdirectory("enkidu-outside-");
        try
        {
            File.WriteAllText(Path.Combine(outside.FullName, "f.txt"), "x");
            var elsewhere = _store.Conversations.Create(null, outside.FullName).Id;

            _catalog.ReconcileChat(chat);
            _catalog.ReconcileChat(elsewhere);

            Assert.Empty(_catalog.List(new FileFilter()));
        }
        finally
        {
            outside.Delete(recursive: true);
        }
    }

    [Fact]
    public void What_was_removed_is_not_looked_at_and_its_path_can_be_used_again()
    {
        Put("files/a.txt", "one");
        _catalog.Reconcile();
        var removed = _catalog.Remove(Assert.Single(_catalog.List(new FileFilter())).Id);

        Put("files/a.txt", "a new file at the same path");
        _catalog.Reconcile();

        Assert.Equal(["files/a.txt"], _catalog.List(new FileFilter()).Select(file => file.Path));
        Assert.Equal(removed.Id, Assert.Single(_catalog.List(new FileFilter(State: FileStates.Removed))).Id);
        Assert.Single(Directory.GetFiles(Path.Combine(_store.Paths.FilesDirectory, "removed")));
    }

    [Fact]
    public void A_link_in_a_files_folder_is_not_followed()
    {
        var outside = Directory.CreateTempSubdirectory("enkidu-outside-");
        try
        {
            File.WriteAllText(Path.Combine(outside.FullName, "secret.txt"), "x");
            Directory.CreateDirectory(_store.Paths.FilesDirectory);
            LinkFolder(Path.Combine(_store.Paths.FilesDirectory, "out"), outside.FullName);

            Assert.Empty(_catalog.List(new FileFilter()));
        }
        finally
        {
            Directory.Delete(Path.Combine(_store.Paths.FilesDirectory, "out"));
            outside.Delete(recursive: true);
        }
    }

    // ##### Large files #####

    [Fact]
    public void A_file_over_the_hashing_limit_is_listed_without_a_hash_and_its_changes_are_seen_by_size()
    {
        var chat = _store.Conversations.Create(null, Folder("big")).Id;
        var path = Path.Combine(Folder("big"), "dump.bin");
        Resize(path, FileCatalog.LargestHashedBytes + 1);

        _catalog.Record(path, chat);
        var recorded = Assert.Single(_catalog.List(new FileFilter()));
        Assert.Equal(FileCatalog.LargestHashedBytes + 1, recorded.SizeBytes);
        Assert.Equal("", recorded.Sha256);

        Resize(path, FileCatalog.LargestHashedBytes + 2);
        _catalog.Reconcile();
        var grown = Assert.Single(_catalog.List(new FileFilter()));
        Assert.Equal(recorded.Id, grown.Id);
        Assert.Equal(FileCatalog.LargestHashedBytes + 2, grown.SizeBytes);
        Assert.Equal("", grown.Sha256);
        Assert.Equal(FileStates.Present, grown.State);
    }

    [Fact]
    public void A_file_gains_and_loses_its_hash_as_it_crosses_the_limit()
    {
        var path = Put("files/x/a.bin", "small");
        _catalog.Reconcile();
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData("small"u8)), Assert.Single(_catalog.List(new FileFilter())).Sha256);

        Resize(path, FileCatalog.LargestHashedBytes + 1);
        _catalog.Reconcile();
        Assert.Equal("", Assert.Single(_catalog.List(new FileFilter())).Sha256);

        File.WriteAllText(path, "small again");
        _catalog.Reconcile();
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData("small again"u8)), Assert.Single(_catalog.List(new FileFilter())).Sha256);
    }

    // ##### Naming a task and filtering #####

    [Fact]
    public void The_listing_names_the_task_and_can_be_narrowed_by_run_chat_and_state()
    {
        var taskId = Guid.CreateVersion7();
        Directory.CreateDirectory(_store.Paths.TasksDirectory);
        File.WriteAllText(Path.Combine(_store.Paths.TasksDirectory, "weekly.md"), $"---\nid: {taskId}\nname: weekly\ntitle: Weekly\n---\nDo it.\n");
        var chat = _store.Conversations.Create(null, Folder("weekly")).Id;
        var other = _store.Conversations.Create(null, Folder("other")).Id;
        var store = new TaskStore(_store.Database, TimeProvider.System);
        var (runId, _) = store.QueueRun(taskId, null);
        store.StartRun(runId, chat);
        _catalog.Record(Put("files/weekly/out.txt", "x"), chat);
        _catalog.Record(Put("files/other/o.txt", "x"), other);

        var mine = Assert.Single(_catalog.List(new FileFilter(RunId: runId)));
        Assert.Equal("weekly", mine.Task);
        Assert.Equal(taskId, mine.TaskId);
        Assert.Equal(["out.txt"], _catalog.List(new FileFilter(TaskId: taskId)).Select(file => file.Name));
        Assert.Equal(["o.txt"], _catalog.List(new FileFilter(ConversationId: other)).Select(file => file.Name));
        Assert.Equal(["files/weekly/out.txt"], _catalog.PathsOfRun(runId));
        Assert.Empty(_catalog.List(new FileFilter(State: FileStates.Missing)));
    }

    [Fact]
    public void A_removed_file_is_no_longer_named_as_made_by_its_run()
    {
        var chat = _store.Conversations.Create(null, Folder("t")).Id;
        var (runId, _) = StartRun(chat);
        _catalog.Record(Put("files/t/a.txt", "a"), chat);
        _catalog.Record(Put("files/t/b.txt", "b"), chat);

        _catalog.Remove(_catalog.List(new FileFilter()).Single(file => file.Name == "a.txt").Id);

        Assert.Equal(["files/t/b.txt"], _catalog.PathsOfRun(runId));
    }

    [Fact]
    public void A_file_written_in_a_chat_handed_work_from_a_run_is_credited_to_that_run()
    {
        var taskId = Guid.CreateVersion7();
        var parent = _store.Conversations.Create(null, Folder("t")).Id;
        var store = new TaskStore(_store.Database, TimeProvider.System);
        var (runId, _) = store.QueueRun(taskId, null);
        store.StartRun(runId, parent);
        var child = _store.Conversations.Create(null, Folder("t")).Id;
        using (var connection = _store.Database.Open())
        {
            connection.Execute("UPDATE conversations SET parent_id = @parent WHERE id = @child", new { parent, child });
        }

        _catalog.Record(Put("files/t/child.txt", "x"), child);

        Assert.Equal(runId, Assert.Single(_catalog.List(new FileFilter())).RunId);
    }

    [Fact]
    public void A_state_that_is_not_one_of_the_three_is_refused()
    {
        var refused = Assert.Throws<FileCatalogException>(() => _catalog.List(new FileFilter(State: "gone")));

        Assert.Equal(ErrorCodes.InvalidRequest, refused.Code);
    }

    // ##### Changing a file #####

    [Fact]
    public void A_file_is_renamed_where_it_is_and_moved_inside_its_own_files_folder()
    {
        Put("files/a/one.txt", "x");
        var id = Only();

        var renamed = _catalog.Change(id, new AgentFileChange(Name: "two.txt"));
        Assert.Equal("files/a/two.txt", renamed.Path);
        Assert.Equal("two.txt", renamed.Name);
        Assert.True(File.Exists(Path.Combine(_store.Paths.FilesDirectory, "a", "two.txt")));
        Assert.False(File.Exists(Path.Combine(_store.Paths.FilesDirectory, "a", "one.txt")));

        var moved = _catalog.Change(id, new AgentFileChange(Path: "b/c/three.txt"));
        Assert.Equal("files/b/c/three.txt", moved.Path);
        Assert.Equal("x", File.ReadAllText(Path.Combine(_store.Paths.FilesDirectory, "b", "c", "three.txt")));
        Assert.Equal(id, Assert.Single(_catalog.List(new FileFilter())).Id);
    }

    [Fact]
    public void A_file_in_a_space_stays_in_that_spaces_files_folder_when_moved()
    {
        Space("billing");
        Put("spaces/billing/files/a.txt", "x");
        var id = Only();

        var moved = _catalog.Change(id, new AgentFileChange(Path: "sub/a.txt"));

        Assert.Equal("spaces/billing/files/sub/a.txt", moved.Path);
        Assert.Equal("billing", moved.Space);
    }

    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("a/../../escape.txt")]
    [InlineData("..")]
    [InlineData("/etc/passwd")]
    [InlineData("a//b.txt")]
    [InlineData("removed/x.txt")]
    [InlineData("a/b.txt/")]
    public void A_path_that_leaves_the_files_folder_or_is_not_a_name_is_refused_and_nothing_moves(string to)
    {
        var path = Put("files/a.txt", "x");
        var id = Only();

        var refused = Assert.Throws<FileCatalogException>(() => _catalog.Change(id, new AgentFileChange(Path: to)));

        Assert.Equal(ErrorCodes.InvalidRequest, refused.Code);
        Assert.True(File.Exists(path));
        Assert.Equal("files/a.txt", _catalog.Get(id)!.Path);
    }

    [Theory]
    [InlineData("a/b.txt")]
    [InlineData("..")]
    [InlineData("")]
    public void A_name_that_is_a_path_or_not_a_name_is_refused(string name)
    {
        Put("files/a.txt", "x");
        var id = Only();

        Assert.Throws<FileCatalogException>(() => _catalog.Change(id, new AgentFileChange(Name: name)));
        Assert.Equal("files/a.txt", _catalog.Get(id)!.Path);
    }

    [Theory]
    [InlineData("C:\\Windows\\x.txt", true)]
    [InlineData("bad:name?.txt", false)]
    public void A_name_or_drive_path_that_Windows_does_not_allow_is_refused_there(string to, bool asPath)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Other systems allow these names, and they stay inside the files folder.");
        Put("files/a.txt", "x");
        var id = Only();

        Assert.Throws<FileCatalogException>(() => _catalog.Change(id, asPath ? new AgentFileChange(Path: to) : new AgentFileChange(Name: to)));
        Assert.Equal("files/a.txt", _catalog.Get(id)!.Path);
    }

    [Fact]
    public void A_move_onto_a_file_or_a_folder_that_is_there_is_refused()
    {
        Put("files/a.txt", "a");
        Put("files/b.txt", "b");
        Directory.CreateDirectory(Path.Combine(_store.Paths.FilesDirectory, "dir"));
        var id = _catalog.List(new FileFilter()).Single(file => file.Name == "a.txt").Id;

        Assert.Equal(ErrorCodes.AlreadyExists, Assert.Throws<FileCatalogException>(() => _catalog.Change(id, new AgentFileChange(Name: "b.txt"))).Code);
        Assert.Equal(ErrorCodes.AlreadyExists, Assert.Throws<FileCatalogException>(() => _catalog.Change(id, new AgentFileChange(Path: "dir"))).Code);
        Assert.Equal("a", File.ReadAllText(Path.Combine(_store.Paths.FilesDirectory, "a.txt")));
    }

    [Fact]
    public void A_name_that_differs_only_in_case_renames_the_file_itself()
    {
        Put("files/report.md", "x");
        var id = Only();

        var renamed = _catalog.Change(id, new AgentFileChange(Name: "Report.md"));

        Assert.Equal("files/Report.md", renamed.Path);
        Assert.Equal(["Report.md"], Directory.EnumerateFiles(_store.Paths.FilesDirectory).Select(Path.GetFileName));
        Assert.Equal((id, "files/Report.md"), (Assert.Single(_catalog.List(new FileFilter())).Id, Assert.Single(_catalog.List(new FileFilter())).Path));
    }

    [Fact]
    public void Where_names_differing_in_case_are_two_files_a_rename_onto_the_other_is_still_refused()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Only a case-sensitive file system holds both names.");
        Put("files/report.md", "lower");
        var id = Only();
        // Made after the catalog last looked, so that only the file itself, and no row, stands in the way.
        Put("files/Report.md", "upper");

        var refused = Assert.Throws<FileCatalogException>(() => _catalog.Change(id, new AgentFileChange(Name: "Report.md")));

        Assert.Equal(ErrorCodes.AlreadyExists, refused.Code);
        Assert.Equal("lower", File.ReadAllText(Path.Combine(_store.Paths.FilesDirectory, "report.md")));
        Assert.Equal("upper", File.ReadAllText(Path.Combine(_store.Paths.FilesDirectory, "Report.md")));
    }

    [Fact]
    public void A_move_to_another_folder_with_a_name_in_other_case_is_refused_when_that_folder_has_the_name_in_its_own_case()
    {
        Assert.SkipWhen(OperatingSystem.IsLinux(), "A case-sensitive file system has two files here, so there is nothing in the way.");
        Put("files/a/x.md", "mine");
        Put("files/b/x.md", "theirs");
        var id = _catalog.List(new FileFilter()).Single(file => file.Path == "files/a/x.md").Id;

        var refused = Assert.Throws<FileCatalogException>(() => _catalog.Change(id, new AgentFileChange(Path: "b/X.md")));

        Assert.Equal(ErrorCodes.AlreadyExists, refused.Code);
        Assert.Equal("theirs", File.ReadAllText(Path.Combine(_store.Paths.FilesDirectory, "b", "x.md")));
    }

    [Fact]
    public void A_move_onto_the_path_of_a_file_that_is_missing_is_refused_and_not_a_database_error()
    {
        var gone = Put("files/gone.txt", "g");
        Put("files/a.txt", "a");
        _catalog.Reconcile();
        File.Delete(gone);
        _catalog.Reconcile();
        var id = _catalog.List(new FileFilter()).Single(file => file.Name == "a.txt").Id;

        var refused = Assert.Throws<FileCatalogException>(() => _catalog.Change(id, new AgentFileChange(Name: "gone.txt")));

        Assert.Equal(ErrorCodes.AlreadyExists, refused.Code);
        Assert.True(File.Exists(Path.Combine(_store.Paths.FilesDirectory, "a.txt")));
    }

    [Fact]
    public void A_file_cannot_be_renamed_and_moved_at_once_and_a_missing_file_cannot_be_moved()
    {
        var path = Put("files/a.txt", "x");
        var id = Only();
        Assert.Throws<FileCatalogException>(() => _catalog.Change(id, new AgentFileChange(Name: "b.txt", Path: "c.txt")));

        File.Delete(path);
        _catalog.Reconcile();
        Assert.Equal(ErrorCodes.NotFound, Assert.Throws<FileCatalogException>(() => _catalog.Change(id, new AgentFileChange(Name: "b.txt"))).Code);
    }

    [Fact]
    public void A_description_is_set_trimmed_and_taken_away_by_an_empty_one_and_must_be_a_line()
    {
        Put("files/a.txt", "x");
        var id = Only();

        Assert.Equal("The Q3 report", _catalog.Change(id, new AgentFileChange(Description: "  The Q3 report ")).Description);
        Assert.Equal("The Q3 report", _catalog.Change(id, new AgentFileChange(Name: "b.txt")).Description);
        Assert.Null(_catalog.Change(id, new AgentFileChange(Description: "")).Description);
        Assert.Throws<FileCatalogException>(() => _catalog.Change(id, new AgentFileChange(Description: "two\nlines")));
        Assert.Throws<FileCatalogException>(() => _catalog.Change(id, new AgentFileChange(Description: new string('x', FileCatalog.LongestDescription + 1))));
    }

    [Fact]
    public void A_description_given_to_a_file_survives_a_look_at_the_folder()
    {
        Put("files/a.txt", "x");
        var id = Only();
        _catalog.Change(id, new AgentFileChange(Description: "kept"));

        File.WriteAllText(Path.Combine(_store.Paths.FilesDirectory, "a.txt"), "changed");
        _catalog.Reconcile();

        Assert.Equal("kept", _catalog.Get(id)!.Description);
    }

    [Fact]
    public void A_folder_that_became_a_link_does_not_take_a_moved_file_out_of_the_files_folder()
    {
        var outside = Directory.CreateTempSubdirectory("enkidu-outside-");
        try
        {
            var path = Put("files/a.txt", "x");
            var id = Only();
            LinkFolder(Path.Combine(_store.Paths.FilesDirectory, "out"), outside.FullName);

            Assert.Throws<FileCatalogException>(() => _catalog.Change(id, new AgentFileChange(Path: "out/a.txt")));

            Assert.True(File.Exists(path));
            Assert.Empty(outside.GetFiles());
        }
        finally
        {
            Directory.Delete(Path.Combine(_store.Paths.FilesDirectory, "out"));
            outside.Delete(recursive: true);
        }
    }

    // ##### Removing a file #####

    [Fact]
    public void A_removed_file_is_moved_into_removed_with_the_time_in_its_name_and_its_row_says_so()
    {
        var path = Put("files/a/report.md", "x");
        var id = Only();

        var removed = _catalog.Remove(id);

        Assert.False(File.Exists(path));
        Assert.Equal(FileStates.Removed, removed.State);
        Assert.Matches(@"^files/removed/report-\d{8}-\d{6}\.md$", removed.Path);
        Assert.Equal("x", File.ReadAllText(Path.Combine(_store.Paths.Home, removed.Path.Replace('/', Path.DirectorySeparatorChar))));
        Assert.Empty(_catalog.List(new FileFilter()));
        Assert.Equal(id, Assert.Single(_catalog.List(new FileFilter(State: FileStates.Removed))).Id);
    }

    [Fact]
    public void Two_files_of_one_name_removed_in_one_second_do_not_overwrite_each_other()
    {
        Put("files/a/same.txt", "first");
        Put("files/b/same.txt", "second");
        foreach (var file in _catalog.List(new FileFilter()))
        {
            _catalog.Remove(file.Id);
        }

        Assert.Equal(["first", "second"], Directory.GetFiles(Path.Combine(_store.Paths.FilesDirectory, "removed")).Select(File.ReadAllText).Order());
    }

    [Fact]
    public void A_file_in_a_space_is_removed_into_that_spaces_removed_folder()
    {
        Space("billing");
        Put("spaces/billing/files/a.txt", "x");

        var removed = _catalog.Remove(Only());

        Assert.StartsWith("spaces/billing/files/removed/a-", removed.Path);
        Assert.Single(Directory.GetFiles(Path.Combine(_store.Paths.SpacesDirectory, "billing", "files", "removed")));
    }

    [Fact]
    public void A_missing_file_can_be_removed_and_one_removed_already_cannot_be_changed_or_removed_again()
    {
        var path = Put("files/a.txt", "x");
        var id = Only();
        File.Delete(path);
        _catalog.Reconcile();

        var removed = _catalog.Remove(id);

        Assert.Equal(FileStates.Removed, removed.State);
        Assert.Equal("files/a.txt", removed.Path);
        Assert.Throws<FileCatalogException>(() => _catalog.Remove(id));
        Assert.Throws<FileCatalogException>(() => _catalog.Change(id, new AgentFileChange(Description: "x")));
    }

    [Fact]
    public void An_unknown_id_is_not_found()
    {
        Assert.Null(_catalog.Get(Guid.CreateVersion7()));
        Assert.Equal(ErrorCodes.NotFound, Assert.Throws<FileCatalogException>(() => _catalog.Remove(Guid.CreateVersion7())).Code);
        Assert.Equal(ErrorCodes.NotFound, Assert.Throws<FileCatalogException>(() => _catalog.Content(Guid.CreateVersion7())).Code);
    }

    // ##### Serving a file #####

    [Fact]
    public void The_content_of_a_present_file_is_its_path_media_type_and_name_and_a_gone_or_removed_file_has_none()
    {
        var path = Put("files/a/pic.png", "not really a png");
        var id = Only();

        var content = _catalog.Content(id);

        Assert.Equal(path, content.FullPath);
        Assert.Equal("image/png", content.MediaType);
        Assert.Equal("pic.png", content.Name);

        File.Delete(path);
        _catalog.Reconcile();
        Assert.Equal(ErrorCodes.NotFound, Assert.Throws<FileCatalogException>(() => _catalog.Content(id)).Code);
    }

    [Fact]
    public void A_removed_file_has_no_content_to_serve()
    {
        Put("files/a.txt", "x");
        var id = Only();
        _catalog.Remove(id);

        Assert.Equal(ErrorCodes.NotFound, Assert.Throws<FileCatalogException>(() => _catalog.Content(id)).Code);
    }

    [Fact]
    public void A_file_that_a_link_now_leads_out_of_the_files_folder_is_not_served()
    {
        var outside = Directory.CreateTempSubdirectory("enkidu-outside-");
        try
        {
            Put("files/a/secret.txt", "x");
            var id = Only();
            File.WriteAllText(Path.Combine(outside.FullName, "secret.txt"), "outside");
            Directory.Delete(Path.Combine(_store.Paths.FilesDirectory, "a"), recursive: true);
            LinkFolder(Path.Combine(_store.Paths.FilesDirectory, "a"), outside.FullName);

            Assert.Throws<FileCatalogException>(() => _catalog.Content(id));
        }
        finally
        {
            Directory.Delete(Path.Combine(_store.Paths.FilesDirectory, "a"));
            outside.Delete(recursive: true);
        }
    }

    // ##### Helpers #####

    // The one row there is.
    private Guid Only() => Assert.Single(_catalog.List(new FileFilter())).Id;

    // A file under the home folder, given as a path relative to it.
    private string Put(string relative, string text)
    {
        var path = Path.Combine(_store.Paths.Home, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    // Sets the length without writing the bytes, which is how a file past the hashing limit is made quickly.
    private static void Resize(string path, long length)
    {
        using var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        stream.SetLength(length);
    }

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_store.Paths.FilesDirectory, name)).FullName;

    private (Guid RunId, Guid TaskId) StartRun(Guid conversationId)
    {
        var taskId = Guid.CreateVersion7();
        var store = new TaskStore(_store.Database, TimeProvider.System);
        var (runId, _) = store.QueueRun(taskId, null);
        store.StartRun(runId, conversationId);
        return (runId, taskId);
    }

    private Guid Space(string name)
    {
        var id = Guid.CreateVersion7();
        var directory = Directory.CreateDirectory(Path.Combine(_store.Paths.SpacesDirectory, name)).FullName;
        File.WriteAllText(Path.Combine(directory, SpaceLibrary.FileName), $"---\nid: {id}\nname: {name}\ndescription: A space.\n---\n");
        return id;
    }

    private static void LinkFolder(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }

        using var made = Process.Start(
            new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target]) { CreateNoWindow = true, RedirectStandardOutput = true })!;
        made.WaitForExit();
        Assert.Equal(0, made.ExitCode);
    }
}
