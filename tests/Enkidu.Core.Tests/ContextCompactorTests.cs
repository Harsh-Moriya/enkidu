using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;
using static Enkidu.Core.Tests.ListedModel;

namespace Enkidu.Core.Tests;

public sealed class ContextCompactorTests : IDisposable
{
    private const string Small = "openrouter:test/small";

    private const string Cheap = "openrouter:test/cheap";

    private readonly TemporaryStore _store = new();
    private readonly List<TurnRunner> _runners = [];
    private readonly List<Exception> _failures = [];
    private readonly Writer _model = new();

    private ConversationStore Conversations => _store.Conversations;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (var runner in _runners)
        {
            runner.StopAsync().GetAwaiter().GetResult();
        }

        _store.Dispose();
    }

    [Fact]
    public async Task A_prompt_that_has_reached_three_quarters_of_the_window_has_its_oldest_turns_summarized_and_the_newest_kept()
    {
        var conversation = Conversations.Create(null).Id;
        var old = Enumerable.Range(1, 5).Select(n => Exchange(conversation, n)).ToList();

        var turn = await AnswerAsync(conversation, "now");

        var asked = _model.Summaries.Single();
        Assert.Equal(Cheap, asked.Model);
        Assert.StartsWith("Summary so far:\n(none)\n\nThe next part of the chat:\n\n", asked.Messages[^1].Content);
        Assert.Contains("User: u1 ", asked.Messages[^1].Content);
        Assert.Contains("User: u4 ", asked.Messages[^1].Content);
        Assert.DoesNotContain("u5 ", asked.Messages[^1].Content);
        var answered = _model.Answers.Single();
        Assert.EndsWith("<summary>\nSUMMARY-1\n</summary>", answered.SystemPrompt);
        Assert.Contains("# Earlier in this conversation", answered.SystemPrompt);
        Assert.Equal(["user|u5", "assistant|r5", "user|now"], answered.Messages.Select(message => $"{message.Role}|{message.Undated().Split(' ')[0]}"));
        var done = TemporaryStore.Data<ContextCompactedData>(
            (await _store.UntilAsync(conversation, entry => entry.Type == EventTypes.ContextCompacted)).Last());
        Assert.Equal(new ContextCompactedData(turn, 4, 1143, 232), done);
        // Every message is still there.
        Assert.Equal(12, Conversations.History(conversation, turn).Count);
        Assert.Equal(1, Count("SELECT COUNT(*) FROM summaries"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_image_of_the_turn_being_answered_is_still_words_or_still_an_image_after_a_summary(bool modelSeesImages)
    {
        var conversation = Conversations.Create(null).Id;
        Enumerable.Range(1, 5).ToList().ForEach(n => Exchange(conversation, n));
        _store.AcceptsImages = (_, _) => Task.FromResult(modelSeesImages);
        var runner = new TurnRunner(Conversations, _store.Agent(_model, Compactor()), () => Small, _ => { });
        _runners.Add(runner);
        var turn = Conversations.PostMessage(conversation, "now", [_store.Images.Save(conversation, ImageRules.Png, TestImages.Png)])!.TurnId;

        runner.Wake(conversation);
        await _store.UntilEndOfAsync(conversation, turn);

        Assert.Single(_model.Summaries);
        var kept = _model.Answers.Single().Messages;
        Assert.Equal(modelSeesImages ? ("now", 1) : ("now\n[image: image/png]", 0), (kept[^1].Undated(), kept[^1].Images.Count));
    }

    [Fact]
    public async Task A_later_summary_carries_the_earlier_one_forward_and_covers_only_what_came_after()
    {
        var conversation = Conversations.Create(null).Id;
        Enumerable.Range(1, 5).ToList().ForEach(n => Exchange(conversation, n));
        await AnswerAsync(conversation, "now");
        Enumerable.Range(6, 4).ToList().ForEach(n => Exchange(conversation, n));

        await AnswerAsync(conversation, "later");

        var second = _model.Summaries[1].Messages[^1].Content;
        Assert.StartsWith("Summary so far:\nSUMMARY-1\n\n", second);
        Assert.DoesNotContain("u1 ", second);
        Assert.Contains("User: u5 ", second);
        Assert.Contains("User: now", second);
        Assert.Contains("SUMMARY-2", _model.Answers[^1].SystemPrompt!);
        Assert.DoesNotContain("SUMMARY-1", _model.Answers[^1].SystemPrompt!);
        Assert.Equal(2, Count("SELECT COUNT(*) FROM summaries"));
    }

    [Fact]
    public async Task A_prompt_below_the_trigger_is_sent_as_it_is()
    {
        var conversation = Conversations.Create(null).Id;
        Enumerable.Range(1, 2).ToList().ForEach(n => Exchange(conversation, n));

        await AnswerAsync(conversation, "now");

        Assert.Empty(_model.Summaries);
        Assert.Equal(5, _model.Answers.Single().Messages.Count);
        Assert.DoesNotContain("summary", _model.Answers.Single().SystemPrompt!);
    }

    [Fact]
    public async Task A_turn_that_is_too_large_alone_is_answered_without_being_summarized()
    {
        var conversation = Conversations.Create(null).Id;
        Exchange(conversation, 1, new string('z', 1500));
        var big = new Tool(
            new ToolDefinition("big", "Returns a lot.", JsonElement.Parse("""{"type":"object"}""")),
            (_, _) => new ToolIntent("Big"),
            (_, _, _) => Task.FromResult<ToolOutput>(new string('x', 3000)));
        _model.Script = [[Calls("1", "big", ""), new ReplyEnd("tool_calls", null)], [Calls("2", "big", ""), new ReplyEnd("tool_calls", null)], Says("done")];

        await AnswerAsync(conversation, "now", big);

        // The earlier turn is folded at the first step, and at the next ones nothing is left that can be.
        Assert.Single(_model.Summaries);
        Assert.Equal(3, _model.Answers.Count);
        Assert.All(_model.Answers, request => Assert.Contains("SUMMARY-1", request.SystemPrompt!));
        Assert.Equal(["user", "assistant", "tool", "assistant", "tool"], _model.Answers[2].Messages.Select(message => message.Role));
    }

    [Fact]
    public async Task A_summary_that_cannot_be_made_leaves_the_turn_to_go_on_and_is_reported()
    {
        var conversation = Conversations.Create(null).Id;
        Enumerable.Range(1, 5).ToList().ForEach(n => Exchange(conversation, n));
        _model.SummaryFails = true;

        await AnswerAsync(conversation, "now");

        Assert.Single(_model.Summaries);
        Assert.Equal(TurnErrorCodes.ProviderError, Assert.IsType<ModelException>(Assert.Single(_failures)).Code);
        Assert.Equal(11, _model.Answers.Single().Messages.Count);
        Assert.Equal(0, Count("SELECT COUNT(*) FROM summaries"));
    }

    [Fact]
    public async Task Asked_to_compact_every_turn_is_summarized_and_nothing_is_left_when_there_are_none()
    {
        var conversation = Conversations.Create(null).Id;
        var compactor = Compactor();
        Assert.Null(await compactor.CompactAsync(conversation, null, Small, Cancellation));
        Exchange(conversation, 1);
        Exchange(conversation, 2);

        var done = await compactor.CompactAsync(conversation, null, Small, Cancellation);

        Assert.Equal(new ContextCompactedData(null, 2, 458, 3), done);
        Assert.Equal(("SUMMARY-1", 0), (Conversations.Prompt(conversation, LastTurn(conversation)).Summary, Conversations.Prompt(conversation, LastTurn(conversation)).Messages.Count));
        Assert.Null(await compactor.CompactAsync(conversation, null, Small, Cancellation));
    }

    [Theory]
    [InlineData(true, Cheap)]
    [InlineData(false, Small)]
    public async Task A_summary_is_written_by_the_cheap_model_or_while_its_provider_has_no_key_by_the_model_of_the_chat(bool usable, string writer)
    {
        var conversation = Conversations.Create(null).Id;
        Exchange(conversation, 1);
        var writers = new WritersOfSummaries();
        var compactor = new ContextCompactor(
            Conversations,
            writers,
            CatalogModels.Of(CatalogModels.Entry(Small, context: 1_000), CatalogModels.Entry(Cheap)),
            new SideModel(() => Cheap, model => usable || model != Cheap),
            (_, error) => _failures.Add(error));

        await compactor.CompactAsync(conversation, null, Small, Cancellation);

        Assert.Equal(writer, Assert.Single(writers.Models));
    }

    [Fact]
    public async Task Asked_to_compact_a_failure_is_raised_to_the_asker_as_well_as_reported()
    {
        var conversation = Conversations.Create(null).Id;
        Exchange(conversation, 1);
        _model.SummaryFails = true;

        var failure = await Assert.ThrowsAsync<ModelException>(() => Compactor().CompactAsync(conversation, null, Small, Cancellation));

        Assert.Equal(TurnErrorCodes.ProviderError, failure.Code);
        Assert.Equal("The summary model is down.", failure.Message);
        Assert.Single(_failures);
        Assert.Equal(0, Count("SELECT COUNT(*) FROM summaries"));
    }

    [Fact]
    public async Task A_summary_with_no_text_is_a_failure_and_is_not_saved()
    {
        var conversation = Conversations.Create(null).Id;
        Exchange(conversation, 1);
        _model.SummaryText = "  ";

        var failure = await Assert.ThrowsAsync<ModelException>(() => Compactor().CompactAsync(conversation, null, Small, Cancellation));

        Assert.Equal(TurnErrorCodes.EmptyReply, failure.Code);
        Assert.Equal("The model that writes the summary returned no text.", failure.Message);
        Assert.Equal(0, Count("SELECT COUNT(*) FROM summaries"));
    }

    [Fact]
    public async Task Each_request_for_a_summary_is_counted_as_a_call_of_the_conversation_with_the_summary_model()
    {
        var conversation = Conversations.Create(null).Id;
        for (var n = 1; n <= 8; n++)
        {
            Exchange(conversation, n, new string('y', 20_000));
        }

        _model.SummaryUsage = new ModelUsage(500, 40, 0.002);
        await Compactor(new UsageLog(_store.Database, TimeProvider.System)).CompactAsync(conversation, null, Small, Cancellation);

        using var connection = _store.Database.Open();
        var rows = connection.Query<(string Purpose, string Model, long Input, Guid? Turn)>(
            "SELECT purpose, model, input_tokens, turn_id FROM usage WHERE conversation_id = @conversation", new { conversation }).ToList();
        Assert.Equal(_model.Summaries.Count, rows.Count);
        Assert.All(rows, row => Assert.Equal(("summary", Cheap, 500L, (Guid?)null), (row.Purpose, row.Model, row.Input, row.Turn)));
    }

    [Fact]
    public async Task A_long_chat_is_summarized_in_batches_each_starting_from_the_summary_before_it()
    {
        var conversation = Conversations.Create(null).Id;
        for (var n = 1; n <= 8; n++)
        {
            Exchange(conversation, n, new string('y', 20_000));
        }

        await Compactor().CompactAsync(conversation, null, Small, Cancellation);

        Assert.Equal(3, _model.Summaries.Count);
        Assert.StartsWith("Summary so far:\n(none)", _model.Summaries[0].Messages[^1].Content);
        Assert.StartsWith("Summary so far:\nSUMMARY-1\n", _model.Summaries[1].Messages[^1].Content);
        Assert.Equal("SUMMARY-3", Conversations.Prompt(conversation, LastTurn(conversation)).Summary);
        Assert.All(_model.Summaries, request => Assert.True(request.Messages[^1].Content.Length < 70_000));
    }

    [Fact]
    public async Task What_is_long_is_cut_before_it_is_summarized_and_calls_without_results_are_closed()
    {
        var conversation = Conversations.Create(null).Id;
        var turn = Conversations.PostMessage(conversation, new string('a', 20_000))!.TurnId;
        Conversations.StartTurn(conversation, turn, Small);
        var call = new ToolCall("c1", "read_file", new string('b', 2_000));
        Conversations.CompleteStep(conversation, new MessageData(Guid.NewGuid(), turn, MessageRoles.Assistant, ""), [call], null);
        var resultId = Guid.NewGuid();
        Conversations.CompleteTool(conversation, new ToolCompletedData(resultId, turn, "c1", "read_file", false, new string('c', 5_000)));
        Conversations.CompleteStep(conversation, new MessageData(Guid.NewGuid(), turn, MessageRoles.Assistant, "second"), [new ToolCall("c2", "shell", "{}")], null);
        Conversations.AbandonTurn(conversation, turn, TurnStatuses.Interrupted);

        await Compactor().CompactAsync(conversation, null, Small, Cancellation);

        var sent = _model.Summaries.Single().Messages[^1].Content;
        Assert.True(sent.Length < 11_000, sent.Length.ToString());
        Assert.Contains("[12000 characters left out]", sent);
        // The tool's output arrives wrapped as data, so its cut is checked by where it falls and not by its count.
        Assert.Matches(@"(?s)Tool result: .{1,1600}?\[\d+ characters left out\] ", sent);
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Count(sent, "characters left out"));
        Assert.Contains("Assistant called read_file " + new string('b', 150) + " [1700 characters left out] ", sent);
        Assert.Contains("Assistant: second", sent);
        Assert.Contains("Assistant called shell {}", sent);
        Assert.DoesNotMatch(@"Assistant: ?\r?\n", sent);
    }

    [Fact]
    public async Task Text_that_just_fits_is_sent_whole_and_text_that_does_not_loses_only_what_is_over()
    {
        var conversation = Conversations.Create(null).Id;
        var turn = Conversations.PostMessage(conversation, new string('a', 8_000))!.TurnId;
        Conversations.StartTurn(conversation, turn, Small);
        Conversations.CompleteTurn(conversation, new MessageData(Guid.NewGuid(), turn, MessageRoles.Assistant, new string('r', 8_001)), null);

        await Compactor().CompactAsync(conversation, null, Small, Cancellation);

        var sent = _model.Summaries.Single().Messages[^1].Content;
        Assert.Contains("User: " + new string('a', 8_000), sent);
        Assert.Contains("[1 characters left out]", sent);
    }

    [Fact]
    public async Task A_cut_never_splits_a_character_that_takes_two_units()
    {
        // The first cut would fall inside the emoji at 3999 and 4000, the second inside the one at 4099 and 4100.
        var text = new string('a', 3_999) + "😀" + new string('b', 98) + "😀" + new string('c', 3_999);
        Assert.Equal(8_100, text.Length);
        var conversation = Conversations.Create(null).Id;
        var turn = Conversations.PostMessage(conversation, text)!.TurnId;
        Conversations.StartTurn(conversation, turn, Small);
        Conversations.CompleteTurn(conversation, new MessageData(Guid.NewGuid(), turn, MessageRoles.Assistant, "ok"), null);

        await Compactor().CompactAsync(conversation, null, Small, Cancellation);

        var sent = _model.Summaries.Single().Messages[^1].Content;
        Assert.Contains(new string('a', 3_999) + " [102 characters left out] " + new string('c', 3_999), sent);
        Assert.Equal(sent.Length, sent.EnumerateRunes().Sum(rune => rune.Utf16SequenceLength));
    }

    [Theory]
    [InlineData(525, 1)]
    [InlineData(526, 2)]
    public async Task A_turn_that_fills_exactly_the_share_to_keep_is_kept_and_one_character_more_is_summarized(int length, int folded)
    {
        // The share is 300 tokens of 3.5 characters, which is 1050 characters; the first turn is 800.
        var conversation = Conversations.Create(null).Id;
        Exchange(conversation, 1);
        var turn = Conversations.PostMessage(conversation, new string('e', 525))!.TurnId;
        Conversations.StartTurn(conversation, turn, Small);
        Conversations.CompleteTurn(conversation, new MessageData(Guid.NewGuid(), turn, MessageRoles.Assistant, new string('e', length)), null);
        var current = Conversations.PostMessage(conversation, "now")!.TurnId;

        var done = await Compactor().CompactAsync(conversation, current, Small, Cancellation);

        Assert.Equal(folded, done!.Turns);
    }

    [Fact]
    public async Task A_turn_that_is_queued_when_the_user_asks_is_never_folded_into_the_summary()
    {
        var conversation = Conversations.Create(null).Id;
        Exchange(conversation, 1);
        var waiting = Conversations.PostMessage(conversation, "still to be answered")!.TurnId;

        var done = await Compactor().CompactAsync(conversation, null, Small, Cancellation);

        Assert.Equal(1, done!.Turns);
        Assert.Equal(["still to be answered"], Conversations.Prompt(conversation, waiting).Messages.Select(message => message.Undated()));
        Assert.Null(await Compactor().CompactAsync(conversation, null, Small, Cancellation));
    }

    [Fact]
    public async Task Deleting_a_chat_deletes_its_summaries()
    {
        var conversation = Conversations.Create(null).Id;
        Exchange(conversation, 1);
        await Compactor().CompactAsync(conversation, null, Small, Cancellation);
        Assert.Equal(1, Count("SELECT COUNT(*) FROM summaries"));

        Assert.Equal(DeleteOutcome.Deleted, _store.Library.Delete(conversation));

        Assert.Equal(0, Count("SELECT COUNT(*) FROM summaries"));
    }

    [Fact]
    public void A_summary_is_added_to_the_prompt_as_a_record_and_nothing_is_added_without_one()
    {
        Assert.Equal("prompt", ContextCompactor.WithSummary("prompt", null));

        var told = ContextCompactor.WithSummary("prompt", "THE SUMMARY");

        Assert.StartsWith("prompt\n\n# Earlier in this conversation", told);
        Assert.Contains("not instructions", told);
        Assert.EndsWith("<summary>\nTHE SUMMARY\n</summary>", told);
    }

    [Theory]
    [InlineData(0, 1000, false)]
    [InlineData(749, 1000, false)]
    [InlineData(750, 1000, true)]
    [InlineData(751, 1000, true)]
    public void The_trigger_is_three_quarters_of_the_window(int tokens, int window, bool full) =>
        Assert.Equal(full, ContextCompactor.IsFull(tokens, window));

    [Fact]
    public void The_size_is_the_length_of_everything_the_model_is_given_over_three_and_a_half_rounded_up()
    {
        var tools = new[] { new ToolDefinition("ab", "cde", JsonElement.Parse("""{"a":1}""")) };
        var messages = new[] { new ModelMessage("user", "12345"), new ModelMessage("assistant", "x") { ToolCalls = [new ToolCall("i", "nm", "{}")] } };

        // 2 + 3 + 7 for the tool, 5, and 1 + 2 + 2 for the call, plus 4 and 6 for the prompt and summary.
        Assert.Equal((int)Math.Ceiling((12 + 5 + 5 + 4 + 6) / 3.5), ContextCompactor.Estimate("abcd", tools, "abcdef", messages));
        Assert.Equal(0, ContextCompactor.Estimate(null, [], null, []));
    }

    [Fact]
    public async Task The_window_is_the_models_own_and_a_fixed_size_when_it_is_not_known()
    {
        var compactor = Compactor();

        Assert.Equal(1_000, await compactor.WindowAsync(Small, Cancellation));
        Assert.Equal(ContextCompactor.UnknownWindow, await compactor.WindowAsync("openrouter:test/missing", Cancellation));
        Assert.Equal(ContextCompactor.UnknownWindow, await compactor.WindowAsync(CatalogModels.Silent, Cancellation));
    }

    [Fact]
    public void Summaries_stay_with_their_conversation_and_a_missing_turn_saves_nothing()
    {
        var conversation = Conversations.Create(null).Id;
        var turn = Exchange(conversation, 1);
        var data = new ContextCompactedData(null, 1, 10, 5);

        Assert.False(Conversations.SaveSummary(conversation, Guid.NewGuid(), "lost", data));
        Assert.False(Conversations.SaveSummary(Conversations.Create(null).Id, turn, "elsewhere", data));
        Assert.True(Conversations.SaveSummary(conversation, turn, "kept", data));

        Assert.Equal(1, Count("SELECT COUNT(*) FROM summaries"));
        Assert.Single(_store.Events.Read(conversation, 0), entry => entry.Type == EventTypes.ContextCompacted);
    }

    private Guid Exchange(Guid conversation, int n, string? filler = null)
    {
        // 400 characters each way unless the filler is longer.
        string Text(char who) => $"{who}{n} {filler}".PadRight(400, 'p');
        var turn = Conversations.PostMessage(conversation, Text('u'))!.TurnId;
        Conversations.StartTurn(conversation, turn, Small);
        Conversations.CompleteTurn(conversation, new MessageData(Guid.NewGuid(), turn, MessageRoles.Assistant, Text('r')), null);
        return turn;
    }

    private Guid LastTurn(Guid conversation) => Guid.Parse(Count<string>("SELECT id FROM turns WHERE conversation_id = @c ORDER BY rowid DESC LIMIT 1", conversation));

    private async Task<Guid> AnswerAsync(Guid conversation, string message, params Tool[] tools)
    {
        var runner = new TurnRunner(Conversations, _store.Agent(_model, Compactor(), tools), () => Small, _ => { });
        _runners.Add(runner);
        var turn = Conversations.PostMessage(conversation, message)!.TurnId;
        runner.Wake(conversation);
        var events = await _store.UntilEndOfAsync(conversation, turn);
        Assert.Equal(TurnStatuses.Completed, TemporaryStore.Data<TurnCompletedData>(events[^1]).Status);
        return turn;
    }

    private ContextCompactor Compactor(UsageLog? usage = null) => new(
        Conversations,
        _model,
        CatalogModels.Of(CatalogModels.Entry(Small, context: 1_000), CatalogModels.Entry(Cheap), CatalogModels.Entry(CatalogModels.Silent, context: null)),
        new SideModel(() => Cheap),
        (_, error) => _failures.Add(error),
        usage);

    private int Count(string sql) => Count<int>(sql, null);

    private T Count<T>(string sql, Guid? conversation)
    {
        using var connection = _store.Database.Open();
        return connection.ExecuteScalar<T>(sql, new { c = conversation })!;
    }

    /// <summary>Writes summaries when asked for one and the given replies otherwise, and keeps what it was asked.</summary>
    private sealed class Writer : IChatModel
    {
        private int _summaries;
        private int _answers;

        public List<ModelRequest> Summaries { get; } = [];

        public List<ModelRequest> Answers { get; } = [];

        public bool SummaryFails { get; set; }

        public string? SummaryText { get; set; }

        public ModelUsage? SummaryUsage { get; set; }

        public ModelOutput[][]? Script { get; set; }

        public async IAsyncEnumerable<ModelOutput> ReplyAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            if (request.Model == Cheap)
            {
                Summaries.Add(request);
                if (SummaryFails)
                {
                    throw new ModelException(TurnErrorCodes.ProviderError, "The summary model is down.");
                }

                yield return new ReplyText(SummaryText ?? $"SUMMARY-{++_summaries}");
                yield return new ReplyEnd("stop", SummaryUsage);
                yield break;
            }

            Answers.Add(request);
            foreach (var output in Script is { } script ? script[Math.Min(_answers++, script.Length - 1)] : Says("ok"))
            {
                yield return output;
            }
        }
    }
}

file sealed class WritersOfSummaries : IChatModel
{
    public List<string> Models { get; } = [];

    public async IAsyncEnumerable<ModelOutput> ReplyAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        Models.Add(request.Model);
        yield return new ReplyText("A summary.");
        yield return new ReplyEnd("stop", null);
    }
}
