using Enkidu.Contracts;
using Enkidu.Core.Knowledge;
using Enkidu.Core.Spaces;
using Enkidu.Core.Tasks;
using Enkidu.Core.Team;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class KnowledgeLibrarianTests : IDisposable
{
    private readonly TemporaryStore _store = new();
    private readonly TaskStore _states;
    private readonly TaskEditor _editor;

    public KnowledgeLibrarianTests()
    {
        _states = new TaskStore(_store.Database, TimeProvider.System);
        _editor = new TaskEditor(_store.Paths, _states, TimeProvider.System, []);
    }

    public void Dispose() => _store.Dispose();

    [Fact]
    public void The_task_is_made_held_and_weekly_with_a_limit_on_what_a_run_may_spend_and_how_long_it_waits()
    {
        var said = _editor.Make(editor => editor.Create(KnowledgeLibrarian.NameIn(null), KnowledgeLibrarian.Change(null)));

        var task = Assert.Single(TaskLibrary.ScanAll(_store.Paths).Tasks);
        Assert.Empty(TaskLibrary.ScanAll(_store.Paths).Problems);
        Assert.Equal(("knowledge-librarian", null, "0 9 * * 1", CatchUp.Skip, 48d, 2d), (task.Name, task.Space, task.Cron, task.CatchUp, task.HoldHours, task.CapUsd));
        Assert.Null(task.Agent);
        Assert.Empty(_states.Statuses());
        Assert.EndsWith("It starts held: nothing runs until you release it.", said);
        Assert.True(File.Exists(Path.Combine(_store.Paths.TasksDirectory, "knowledge-librarian.md")));
    }

    [Fact]
    public void The_prompt_names_the_tools_to_use_the_limit_of_a_document_and_which_knowledge_to_write_to()
    {
        var global = KnowledgeLibrarian.Change(null).Prompt!;
        var space = KnowledgeLibrarian.Change("hunt").Prompt!;

        Assert.All([global, space], prompt =>
        {
            Assert.Contains(ReadKnowledgeTool.Name, prompt);
            Assert.Contains($"the {KnowledgeTool.Name} tool", prompt);
            Assert.Contains($"{KnowledgeLibrary.LongestBody} characters", prompt);
            Assert.Contains("the folder removed", prompt);
        });
        Assert.Contains("with where global", global);
        Assert.Contains("tidy the knowledge that works everywhere", global);
        Assert.Contains("with where space", space);
        Assert.Contains("tidy the knowledge of the space hunt", space);
        Assert.Contains("not yours to change today", space);
    }

    [Fact]
    public void A_space_gets_its_own_task_in_the_space_and_the_two_do_not_collide()
    {
        Space("hunt");

        _editor.Make(editor => editor.Create(KnowledgeLibrarian.NameIn(null), KnowledgeLibrarian.Change(null)));
        _editor.Make(editor => editor.Create(KnowledgeLibrarian.NameIn("hunt"), KnowledgeLibrarian.Change("hunt")));

        var tasks = TaskLibrary.ScanAll(_store.Paths).Tasks;
        Assert.Equal([(null, "knowledge-librarian"), ("hunt", "knowledge-librarian")], tasks.Select(task => (task.Space, task.Name)).OrderBy(task => task.Space));
        Assert.True(File.Exists(Path.Combine(_store.Paths.SpacesDirectory, "hunt", "tasks", "knowledge-librarian.md")));
        Assert.Equal("Tidy the knowledge of the space hunt", tasks.Single(task => task.Space == "hunt").Title);
    }

    [Fact]
    public void A_second_task_is_refused_and_the_first_is_left_as_the_user_may_have_changed_it()
    {
        _editor.Make(editor => editor.Create(KnowledgeLibrarian.NameIn(null), KnowledgeLibrarian.Change(null)));
        var file = Path.Combine(_store.Paths.TasksDirectory, "knowledge-librarian.md");
        File.WriteAllText(file, File.ReadAllText(file).Replace("0 9 * * 1", "0 7 * * 5"));

        var refused = Assert.Throws<TeamException>(() => _editor.Make(editor => editor.Create(KnowledgeLibrarian.NameIn(null), KnowledgeLibrarian.Change(null))));

        Assert.Equal(ErrorCodes.AlreadyExists, refused.Code);
        Assert.Equal("0 7 * * 5", Assert.Single(TaskLibrary.ScanAll(_store.Paths).Tasks).Cron);
    }

    private void Space(string name)
    {
        Directory.CreateDirectory(Path.Combine(_store.Paths.SpacesDirectory, name));
        File.WriteAllText(Path.Combine(_store.Paths.SpacesDirectory, name, SpaceLibrary.FileName), $"---\nname: {name}\ndescription: A space.\n---\n");
    }
}
