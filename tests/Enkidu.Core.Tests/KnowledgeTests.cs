using Enkidu.Core.Agents;
using Enkidu.Core.Conversations;
using Enkidu.Core.Knowledge;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class KnowledgeTests : IDisposable
{
    private readonly TemporaryHome _home = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _home.Dispose();

    [Fact]
    public void Documents_are_read_by_path_with_their_description_on_one_line_and_their_day()
    {
        Document("career/cv", "---\ndescription: >\n  My work\n  history.\nupdated: 2026-12-01\n---\n\nTen years.\r\nMore.\n");
        Document("visa", "---\ndescription: Visa notes.\n---\nPending.");
        File.WriteAllText(Path.Combine(_home.Paths.KnowledgeDirectory, "notes.txt"), "not a document");

        var scan = KnowledgeLibrary.Scan(_home.Paths);

        Assert.Empty(scan.Problems);
        Assert.Equal(
            [("career/cv", "My work history.", "2026-12-01", "Ten years.\nMore."), ("visa", "Visa notes.", "", "Pending.")],
            scan.Documents.Select(document => (document.Path, document.Description, document.Updated, document.Body)));
    }

    [Fact]
    public void Without_a_knowledge_folder_there_is_no_knowledge()
    {
        var scan = KnowledgeLibrary.Scan(_home.Paths);

        Assert.Empty(scan.Documents);
        Assert.Empty(scan.Problems);
    }

    [Fact]
    public void A_space_adds_its_documents_and_its_document_at_the_same_path_takes_the_place_of_the_other()
    {
        Document("career/cv", "---\ndescription: General.\n---\nGlobal.");
        Document("career/goals", "---\ndescription: Goals.\n---\nGlobal goals.");
        Document("career/cv", "---\ndescription: For the hunt.\n---\nSpace.", space: "hunt");
        Document("targets", "---\ndescription: Companies.\n---\nList.", space: "hunt");

        var outside = KnowledgeLibrary.Scan(_home.Paths);
        var inside = KnowledgeLibrary.Scan(_home.Paths, "hunt");

        Assert.Equal(["career/cv", "career/goals"], outside.Documents.Select(document => document.Path));
        Assert.Equal(
            [("career/cv", "Space.", "hunt"), ("career/goals", "Global goals.", null), ("targets", "List.", "hunt")],
            inside.Documents.Select(document => (document.Path, document.Body, document.Space)));
    }

    [Theory]
    [InlineData("just words", "must start with a --- block")]
    [InlineData("---\ndescription: d\n", "must start with a --- block")]
    [InlineData("---\ndescription: [unclosed\n---\nBody", "not valid YAML")]
    [InlineData("---\nupdated: 2026-12-01\n---\nBody", "has no description")]
    [InlineData("---\ndescription: ' '\n---\nBody", "has no description")]
    [InlineData("---\ndescription: d\n---\n \n", "holds no text after the front matter")]
    [InlineData("---\ndescription: d\nupdated: yesterday\n---\nBody", "updated must be a day written as yyyy-MM-dd, not \"yesterday\"")]
    [InlineData("---\ndescription: d\nupdated: 2026-13-45\n---\nBody", "updated must be a day")]
    public void A_document_that_cannot_be_used_is_left_out_with_the_reason(string content, string reason)
    {
        Document("topic/bad", content);

        var scan = KnowledgeLibrary.Scan(_home.Paths);

        Assert.Empty(scan.Documents);
        var problem = Assert.Single(scan.Problems);
        Assert.Equal("topic/bad", problem.Path);
        Assert.Contains(reason, problem.Reason);
    }

    [Theory]
    [InlineData(1024, true)]
    [InlineData(1025, false)]
    public void A_description_may_be_a_thousand_and_twenty_four_characters(int length, bool usable)
    {
        Document("long", $"---\ndescription: {new string('d', length)}\n---\nBody");

        var scan = KnowledgeLibrary.Scan(_home.Paths);

        Assert.Equal(usable, scan.Documents.Count == 1);
        Assert.All(scan.Problems, problem => Assert.Equal("The description is longer than 1024 characters.", problem.Reason));
    }

    [Fact]
    public void A_space_s_problem_is_named_with_its_space_and_names_must_be_lowercase_words_with_hyphens()
    {
        Document("Bad_Name", "---\ndescription: d\n---\nBody");
        Document("Odd Folder/x", "---\ndescription: d\n---\nBody");
        Document("fine", "no front matter", space: "hunt");

        var problems = KnowledgeLibrary.Scan(_home.Paths, "hunt").Problems.ToDictionary(problem => problem.Path, problem => problem.Reason);

        Assert.Contains("lowercase letters, digits and single hyphens", problems["Bad_Name"]);
        Assert.Contains("lowercase letters, digits and single hyphens", problems["Odd Folder"]);
        Assert.Contains("must start with a --- block", problems["hunt:fine"]);
        Assert.Equal(3, problems.Count);
    }

    [Fact]
    public void Folders_may_lie_three_deep_and_the_removed_folder_is_never_listed()
    {
        Document("a/b/c/three", "---\ndescription: d\n---\nBody");
        Document("a/b/c/d/four", "---\ndescription: d\n---\nBody");
        Document("removed/old", "---\ndescription: d\n---\nBody");
        Document("a/removed/kept", "---\ndescription: d\n---\nBody");

        var scan = KnowledgeLibrary.Scan(_home.Paths);

        Assert.Equal(["a/b/c/three", "a/removed/kept"], scan.Documents.Select(document => document.Path));
        var problem = Assert.Single(scan.Problems);
        Assert.Equal(("a/b/c/d", "A folder may lie at most 3 folders deep."), (problem.Path, problem.Reason));
    }

    [Theory]
    [InlineData(4000, false)]
    [InlineData(4001, true)]
    public void A_document_over_four_thousand_characters_is_still_read_and_is_marked(int length, bool oversized)
    {
        Document("big", $"---\ndescription: d\n---\n{new string('x', length)}");

        var document = Assert.Single(KnowledgeLibrary.Scan(_home.Paths).Documents);

        Assert.Equal(oversized, document.Oversized);
        Assert.Equal(length, document.Body.Length);
    }

    [Fact]
    public void A_document_edited_since_is_read_again()
    {
        Document("note", "---\ndescription: d\n---\nFirst.");
        Assert.Equal("First.", KnowledgeLibrary.Scan(_home.Paths).Documents[0].Body);

        Document("note", "---\ndescription: d\n---\nSecond.");

        Assert.Equal("Second.", KnowledgeLibrary.Scan(_home.Paths).Documents[0].Body);
    }

    [Fact]
    public void An_allowed_list_keeps_the_folders_and_documents_it_names_and_an_empty_one_keeps_none()
    {
        Document("career/cv", "---\ndescription: d\n---\nBody");
        Document("health/diet", "---\ndescription: d\n---\nBody");
        Document("visa", "---\ndescription: d\n---\nBody");
        Document("broken", "no front matter");

        var some = KnowledgeLibrary.Scan(_home.Paths, allowed: ["career", "visa"]);
        var none = KnowledgeLibrary.Scan(_home.Paths, allowed: []);
        var all = KnowledgeLibrary.Scan(_home.Paths, allowed: null);

        Assert.Equal(["career/cv", "visa"], some.Documents.Select(document => document.Path));
        Assert.Empty(none.Documents);
        Assert.Equal(3, all.Documents.Count);
        Assert.Single(some.Problems);
    }

    [Fact]
    public void A_level_holds_the_folders_below_with_their_counts_and_its_own_documents()
    {
        Document("career/cv", "---\ndescription: d\n---\nBody");
        Document("career/old/one", "---\ndescription: d\n---\nBody");
        Document("career/old/two", "---\ndescription: d\n---\nBody");
        Document("visa", "---\ndescription: d\n---\nBody");
        var scan = KnowledgeLibrary.Scan(_home.Paths);

        var top = scan.Level("");
        var career = scan.Level("career");

        Assert.Equal([("career", 3)], top.Folders);
        Assert.Equal(["visa"], top.Documents.Select(document => document.Path));
        Assert.Equal([("career/old", 2)], career.Folders);
        Assert.Equal(["career/cv"], career.Documents.Select(document => document.Path));
    }

    [Theory]
    [InlineData("knowledge: none", null, true)]
    [InlineData("knowledge: []", null, true)]
    [InlineData("knowledge: [career, visa]", new[] { "career", "visa" }, true)]
    [InlineData("knowledge:\n  - career", new[] { "career" }, true)]
    [InlineData("", null, false)]
    public void An_agent_file_says_what_knowledge_it_may_read(string line, string[]? expected, bool listed)
    {
        Agent("scribe", line);

        var agent = AgentLibrary.Scan(_home.Paths).Agents.Single(found => found.Name == "scribe");

        Assert.Equal(listed ? expected ?? [] : null, agent.Knowledge);
    }

    [Theory]
    [InlineData("knowledge: everything")]
    [InlineData("knowledge: [Career]")]
    [InlineData("knowledge: [a, \"b c\"]")]
    [InlineData("knowledge: {a: b}")]
    public void An_agent_file_with_a_knowledge_key_that_is_neither_none_nor_a_list_of_names_is_left_out(string line)
    {
        Agent("scribe", line);

        var scan = AgentLibrary.Scan(_home.Paths);

        Assert.DoesNotContain(scan.Agents, agent => agent.Name == "scribe");
        Assert.Contains("knowledge must be none, or a list of the names", Assert.Single(scan.Problems).Reason);
    }

    [Fact]
    public async Task The_tool_lists_the_top_level_a_folder_and_returns_a_document()
    {
        Document("career/cv", "---\ndescription: Work history.\nupdated: 2026-12-01\n---\nTen years.");
        Document("career/old/one", "---\ndescription: Earlier.\n---\nBody");
        Document("visa", "---\ndescription: Visa notes.\n---\nPending.");

        var top = await RunAsync("{}");
        var folder = await RunAsync("""{"path":"career"}""");
        var document = await RunAsync("""{"path":"career/cv"}""");

        Assert.Equal(new ToolResult("The top level:\n- career/ (2 documents)\n- visa: Visa notes.", Failed: false), top);
        Assert.Equal(new ToolResult("The folder career:\n- career/old/ (1 document)\n- career/cv: Work history.", Failed: false), folder);
        Assert.Equal(
            new ToolResult("The document career/cv, kept for everywhere, last changed 2026-12-01.\n\nTen years.", Failed: false), document);
    }

    [Theory]
    [InlineData("career/cv.md")]
    [InlineData("/career/cv")]
    [InlineData("career\\cv")]
    [InlineData("  career/cv  ")]
    public async Task The_tool_takes_a_path_as_a_person_might_write_it(string path)
    {
        Document("career/cv", "---\ndescription: d\n---\nBody");

        var result = await RunAsync($$"""{"path":{{System.Text.Json.JsonSerializer.Serialize(path)}}}""");

        Assert.EndsWith("Body", result.Output);
        Assert.False(result.Failed);
    }

    [Fact]
    public async Task A_trailing_slash_names_the_folder_where_a_folder_and_a_document_share_a_name()
    {
        Document("career", "---\ndescription: Overview.\n---\nThe overview.");
        Document("career/cv", "---\ndescription: Work history.\n---\nTen years.");

        var document = await RunAsync("""{"path":"career"}""");
        var folder = await RunAsync("""{"path":"career/"}""");

        Assert.EndsWith("The overview.", document.Output);
        Assert.Equal("The folder career:\n- career/cv: Work history.", folder.Output);
    }

    [Fact]
    public async Task The_tool_says_what_there_is_when_a_path_is_wrong_and_when_there_is_nothing()
    {
        Assert.Equal(new ToolResult("There is no knowledge.", Failed: true), await RunAsync("{}"));
        Assert.Equal(new ToolResult("There is no document or folder named x. There is no knowledge.", Failed: true), await RunAsync("""{"path":"x"}"""));

        Document("career/cv", "---\ndescription: Work history.\n---\nTen years.");

        Assert.Equal(
            new ToolResult("There is no document or folder named x. At the top level:\n- career/ (1 document)", Failed: true),
            await RunAsync("""{"path":"x"}"""));
    }

    [Fact]
    public async Task The_tool_reads_the_space_s_documents_in_a_chat_of_the_space_and_only_what_the_agent_may()
    {
        Document("career/cv", "---\ndescription: d\n---\nGlobal.");
        Document("health/diet", "---\ndescription: d\n---\nPrivate.");
        Document("targets", "---\ndescription: d\n---\nSpace only.", space: "hunt");

        var inSpace = await RunAsync("""{"path":"targets"}""", new ToolContext(null, Space: "hunt"));
        var outside = await RunAsync("""{"path":"targets"}""", new ToolContext(null));
        var limited = await RunAsync("""{"path":"health/diet"}""", new ToolContext(null, Knowledge: ["career"]));
        var limitedTop = await RunAsync("{}", new ToolContext(null, Knowledge: ["career"]));

        Assert.EndsWith("Space only.", inSpace.Output);
        Assert.True(outside.Failed);
        Assert.True(limited.Failed);
        Assert.Equal("The top level:\n- career/ (1 document)", limitedTop.Output);
    }

    [Fact]
    public async Task The_tool_says_what_a_call_would_read_and_a_document_edited_since_is_read_again()
    {
        var asked = new List<ToolIntent>();
        var registry = new ToolRegistry([ReadKnowledgeTool.Create(_home.Paths)], new Secrets(_home.Paths, _ => null), _home.Paths.ToolOutputDirectory);
        Document("note", "---\ndescription: d\n---\nFirst.");

        await registry.RunAsync(new ToolCall("1", "read_knowledge", """{"path":"note"}"""), new ToolContext(null), Guid.NewGuid(), Record, Cancellation);
        await registry.RunAsync(new ToolCall("2", "read_knowledge", "{}"), new ToolContext(null), Guid.NewGuid(), Record, Cancellation);
        Document("note", "---\ndescription: d\n---\nSecond.");
        var again = await RunAsync("""{"path":"note"}""");

        Assert.Equal(["Read the knowledge note", "Read the knowledge list"], asked.Select(intent => intent.Summary));
        Assert.EndsWith("Second.", again.Output);

        Task<string?> Record(ToolIntent intent, CancellationToken cancellationToken)
        {
            asked.Add(intent);
            return Task.FromResult<string?>(null);
        }
    }

    [Fact]
    public void The_prompt_names_each_folder_s_documents_and_describes_the_documents_at_the_top_after_the_skills_and_only_when_there_are_some()
    {
        var without = SystemPrompt.Build(_home.Paths, TimeProvider.System, null);
        Directory.CreateDirectory(Path.Combine(_home.Paths.SkillsDirectory, "tidy"));
        File.WriteAllText(Path.Combine(_home.Paths.SkillsDirectory, "tidy", "SKILL.md"), "---\nname: tidy\ndescription: Tidy up.\n---\nSort.");
        Document("career/cv", "---\ndescription: Work history.\n---\nTen years.");
        Document("career/goals", "---\ndescription: Where to.\n---\nSenior.");
        Document("career/old/one", "---\ndescription: Earlier.\n---\nBody");
        Document("visa", "---\ndescription: Visa notes.\n---\nPending.");
        File.WriteAllText(_home.Paths.InstructionsFile, "Answer in French.");

        var with = SystemPrompt.Build(_home.Paths, TimeProvider.System, null);

        Assert.DoesNotContain("# Knowledge", without);
        Assert.Contains(
            "- tidy: Tidy up.\n\n# Knowledge\n\nThe user keeps documents about themselves and their work. They are not part of this conversation: "
            + "when a request may depend on them, call read_knowledge with the path of a folder or a document before you answer. The top level:"
            + "\n- career/: cv, goals, old/one\n- visa: Visa notes.\n\n# Instructions from ENKIDU.md",
            with);
    }

    [Theory]
    [InlineData(10, "n01, n02, n03, n04, n05, n06, n07, n08, n09, n10")]
    [InlineData(11, "n01, n02, n03, n04, n05, n06, n07, n08, n09, n10, and 1 more")]
    [InlineData(12, "n01, n02, n03, n04, n05, n06, n07, n08, n09, n10, and 2 more")]
    public void A_folder_names_at_most_ten_documents_and_says_how_many_more_there_are(int count, string named)
    {
        for (var number = 1; number <= count; number++)
        {
            Document($"notes/n{number:00}", "---\ndescription: d\n---\nBody");
        }

        var prompt = SystemPrompt.Build(_home.Paths, TimeProvider.System, null);

        Assert.Contains($"\n- notes/: {named}\n", prompt);
    }

    [Fact]
    public void The_prompt_of_an_agent_lists_only_what_it_may_read_and_nothing_for_none()
    {
        Document("career/cv", "---\ndescription: d\n---\nBody");
        Document("health/diet", "---\ndescription: d\n---\nBody");
        Document("targets", "---\ndescription: Companies.\n---\nBody", space: "hunt");
        Agent("limited", "knowledge: [career]");
        Agent("blind", "knowledge: none");
        var agents = AgentLibrary.Scan(_home.Paths).Agents;

        var limited = SystemPrompt.Build(_home.Paths, TimeProvider.System, null, agents.Single(agent => agent.Name == "limited"));
        var blind = SystemPrompt.Build(_home.Paths, TimeProvider.System, null, agents.Single(agent => agent.Name == "blind"));

        Assert.Contains("\n- career/: cv\n", limited);
        Assert.DoesNotContain("health", limited);
        Assert.DoesNotContain("# Knowledge", blind);
    }

    [Fact]
    public void The_prompt_of_a_chat_in_a_space_includes_the_space_s_documents()
    {
        Document("career/cv", "---\ndescription: d\n---\nBody");
        Document("targets", "---\ndescription: Companies.\n---\nBody", space: "hunt");
        var space = new Enkidu.Core.Spaces.SpaceDefinition(Guid.NewGuid(), "hunt", "Job hunt.", null, null, "");

        var prompt = SystemPrompt.Build(_home.Paths, TimeProvider.System, null, space: space);

        Assert.Contains("\n- career/: cv\n- targets: Companies.\n", prompt);
    }

    [Fact]
    public void An_interactive_prompt_ends_the_knowledge_section_with_when_to_save_and_other_prompts_do_not()
    {
        Document("career/cv", "---\ndescription: Work history.\n---\nTen years.");
        File.WriteAllText(_home.Paths.InstructionsFile, "Answer in French.");

        var chat = SystemPrompt.Build(_home.Paths, TimeProvider.System, null, interactive: true);
        var unattended = SystemPrompt.Build(_home.Paths, TimeProvider.System, null);
        var subAgent = SystemPrompt.Build(_home.Paths, TimeProvider.System, null, subAgent: true);

        Assert.Contains(
            "\n- career/: cv\n\nAfter you have done what the user asked, you may suggest one lasting fact as a document, with suggest and kind knowledge. Suggest it only if all of these hold:\n"
            + "- It will still be true in months.\n"
            + "- It is about the user, their work or their projects.\n"
            + "- It will be useful in other conversations, not just this one.\n"
            + "- It is not in the documents above yet. If one covers the topic, update it rather than adding a second.\n"
            + "- It is not about how you should work (that belongs in memory), not something you can read from the files in the working folder, "
            + "and not a secret such as a password or a key.\n"
            + "If you are unsure whether something belongs, suggest nothing and say nothing. Finish the request first, never ask the user a "
            + "question only to file something, and when the user asks you to keep a document, use knowledge, which asks them at once."
            + "\n\n# Instructions from ENKIDU.md",
            chat);
        Assert.DoesNotContain("suggest one lasting fact", unattended);
        Assert.DoesNotContain("suggest one lasting fact", subAgent);
        Assert.Contains("\n- career/: cv\n\n# Instructions from ENKIDU.md", unattended);
    }

    [Fact]
    public void A_chat_with_no_documents_yet_is_still_told_when_to_save_unless_its_agent_may_use_no_knowledge()
    {
        Agent("limited", "knowledge: [career]");
        Agent("blind", "knowledge: none");
        var agents = AgentLibrary.Scan(_home.Paths).Agents;

        var bare = SystemPrompt.Build(_home.Paths, TimeProvider.System, null, interactive: true);
        var limited = SystemPrompt.Build(_home.Paths, TimeProvider.System, null, agents.Single(agent => agent.Name == "limited"), interactive: true);
        var blind = SystemPrompt.Build(_home.Paths, TimeProvider.System, null, agents.Single(agent => agent.Name == "blind"), interactive: true);

        Assert.Contains("# Knowledge\n\nThe user keeps documents about themselves and their work, and there are none yet.\n\nAfter you have done", bare);
        Assert.Contains("there are none yet.", limited);
        Assert.DoesNotContain("# Knowledge", blind);
        Assert.DoesNotContain("suggest one lasting fact", blind);
    }

    [Theory]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    public void Only_a_turn_a_person_asked_for_outside_a_run_is_interactive(bool subAgent, bool handedOver, bool inRun, bool expected)
    {
        var caller = handedOver ? new TurnScope(AgentDefinition.BuiltIn) : null;

        Assert.Equal(expected, new TurnScope(AgentDefinition.BuiltIn, Caller: caller, SubAgent: subAgent, InRun: inRun).Interactive);
    }

    private void Document(string path, string content, string? space = null)
    {
        var file = Path.Combine(_home.Paths.KnowledgeDirectoryOf(space), $"{path}{KnowledgeLibrary.Extension}");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }

    private void Agent(string name, string line)
    {
        var folder = Path.Combine(_home.Paths.AgentsDirectory, name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(
            Path.Combine(folder, AgentLibrary.FileName),
            $"---\nname: {name}\ndescription: Test agent.\n{(line.Length == 0 ? "" : line + "\n")}---\nWork.");
    }

    private Task<ToolResult> RunAsync(string arguments, ToolContext? context = null) =>
        new ToolRegistry([ReadKnowledgeTool.Create(_home.Paths)], new Secrets(_home.Paths, _ => null), _home.Paths.ToolOutputDirectory)
            .RunAsync(
                new ToolCall("call-1", "read_knowledge", arguments),
                context ?? new ToolContext(null),
                Guid.NewGuid(),
                (_, _) => Task.FromResult<string?>(null),
                Cancellation);
}
