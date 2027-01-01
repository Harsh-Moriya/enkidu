using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Enkidu.Cli.Live;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>
/// A chat, in a new conversation or one that is resumed. What is typed is a message, whose reply is shown as it
/// arrives, unless it is a slash command.
/// </summary>
/// <param name="resume">The conversation to carry on; null starts a new one.</param>
/// <param name="choice">A model and reasoning level to give the conversation before anything is said in it.</param>
/// <param name="choose">Picks from a list at a terminal; null where there is none, and then <c>/model</c> is typed out.</param>
/// <param name="agent">The agent a new conversation is had with; null for the space's lead, or the lead agent. Not used when resuming.</param>
/// <param name="space">The space a new conversation is in; null for none. Not used when resuming.</param>
/// <param name="remote">Whether the service is on another computer, where this computer's working folder means nothing.</param>
internal sealed class ChatSession(
    ServiceClient service,
    string workingDirectory,
    ReadEntry read,
    ReadAnswer answer,
    ChatScreen screen,
    Guid? resume = null,
    ChatChoice? choice = null,
    ChooseEntry? choose = null,
    AgentInfo? agent = null,
    SpaceInfo? space = null,
    bool remote = false)
{
    private const int ShownArguments = 100;

    private const int RecentChats = 10;

    // What a terminal can be asked to put on the clipboard in one go.
    private const int MostCopied = 60_000;

    private const int MostModelsShown = 15;

    private static readonly TimeSpan BeforeAskingAgain = TimeSpan.FromSeconds(1);

    private readonly List<(string Name, ImageInput Input)> _images = [];

    // What the calls of the tools that have finished since the last text did, to be said in one line, and what the
    // calls under way are for.
    private readonly List<ToolActivity> _finished = [];
    private readonly Dictionary<string, ToolActivity> _calls = [];

    // Whether the calls themselves are shown, as the model wrote them, and not what they do. A chat read by a program
    // is a log, so there they are.
    private bool _details;

    // What the box completes a slash to, loaded when the chat starts and when it moves to another space. Replaced as a
    // whole, since the box reads them from its own thread.
    private IReadOnlyList<SkillInfo> _skills = [];
    private IReadOnlyList<AgentInfo> _agents = [];
    private IReadOnlyList<SpaceInfo> _spaces = [];

    // The chats announced as a sub-agent's, so that their questions can be said to be.
    private readonly HashSet<Guid> _subAgents = [];

    private Guid _conversationId;

    // The space of the conversation, whose skills and agents the commands list.
    private SpaceInfo? _space;

    // The number of the last event shown, which the next reply is followed from.
    private long _seen;

    private static ContractsJsonContext Json => ContractsJsonContext.Default;

    /// <summary>Runs until <c>/exit</c> or the end of the input.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        _details = !screen.IsLive;
        if (screen.IsLive)
        {
            screen.Welcome(Version(), workingDirectory);
        }
        else
        {
            await screen.HintAsync("Type a message. /help lists the commands, and /exit leaves.");
        }

        if (resume is { } earlier)
        {
            await OpenAsync(earlier, cancellationToken);
        }
        else
        {
            var created = await StartAsync(space, agent?.Id, cancellationToken);
            if (space is not null)
            {
                await screen.HintAsync($"(In the space {space.Name}{await DetailsAsync(created, cancellationToken)}.)");
            }
            else if (agent is { Orchestrator: false })
            {
                await screen.HintAsync($"(Chatting with the agent {agent.Name}.)");
            }
        }

        if (choice is not null)
        {
            await ApplyAsync(choice.Model, choice.Reasoning, cancellationToken);
        }

        await ShowStatusAsync(cancellationToken);
        while (true)
        {
            if (await read(cancellationToken) is not { } entry)
            {
                await GoodbyeAsync();
                return;
            }

            var line = entry.Text;
            // Attached images may go alone, as the service takes a message of only images.
            if (string.IsNullOrWhiteSpace(line) && _images.Count == 0)
            {
                continue;
            }

            if (CommandName(line) is { } name)
            {
                var arguments = line[name.Length..].Trim();
                var skill = await FindSkillAsync(name, cancellationToken);
                if (skill is null)
                {
                    if (!await RunCommandAsync(name, arguments, cancellationToken))
                    {
                        await GoodbyeAsync();
                        return;
                    }

                    continue;
                }

                line = SkillRequest(skill.Name, arguments);
            }

            PostMessageResponse posted;
            try
            {
                posted = await service.PostMessageAsync(
                    _conversationId, line, cancellationToken, _images.Count == 0 ? null : [.. _images.Select(image => image.Input)]);
            }
            catch (ServiceException problem) when (_images.Count > 0 || line.Length > PostMessageRequest.LongestContent)
            {
                // Any images stay attached, so that the message can be sent again, or after another model is chosen.
                await screen.NoticeAsync($"({problem.Message} Your message was not sent.)");
                continue;
            }

            _images.Clear();
            _seen = await AwaitReplyAsync(posted.TurnId, entry.Interrupted);
        }

        // Shows the reply, and has the service stop writing it if the user interrupts.
        async Task<long> AwaitReplyAsync(Guid turnId, CancellationToken interrupted)
        {
            var showing = ShowReplyAsync(_conversationId, _seen, cancellationToken);
            try
            {
                return await showing.WaitAsync(interrupted);
            }
            catch (OperationCanceledException) when (interrupted.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                await service.CancelTurnAsync(_conversationId, turnId, cancellationToken);
                // The turn's end is shown like any other.
                return await showing;
            }
        }
    }

    // A line such as "/etc/hosts is missing" is a message, since no command name holds a second slash. So is one
    // that starts with a space.
    private static string? CommandName(string line)
    {
        if (!line.StartsWith('/') || line.Contains('\n'))
        {
            return null;
        }

        var name = line.Split((char[]?)null, 2)[0];
        return name[1..].All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ? name : null;
    }

    private SlashCommand[] Commands() =>
    [
        new("/help", "List the commands.", (_, _) => ShowHelpAsync()),
        new("/resume", "List recent chats, or carry on with one: /resume <id>.", ResumeAsync),
        new("/new", "Start a new chat here, in the same space.", (_, token) => NewAsync(token)),
        new("/agent", "List the agents, or start a new chat with one: /agent <name>.", AgentAsync),
        new("/space", "List the spaces, or start a new chat in one: /space <name>, or /space none for no space.", SpaceAsync),
        new("/model", "Show or choose this chat's model and reasoning: /model, /model <words>, /model <id> [level].", ModelAsync),
        new("/image", "Attach an image to your next message: /image <path>. /image lists them, /image clear drops them.", ImageAsync),
        new("/skills", "List the skills. /<skill-name> [arguments] runs one.", (_, token) => SkillsAsync(token)),
        new("/tools", "List the custom tools you wrote, and whether each is trusted.", (_, token) => ToolsAsync(token)),
        new("/details", "Show the tool calls as the model made them, or hide them again: /details on, /details off.", (words, _) => DetailsAsync(words)),
        new("/rename", "Give this chat a title: /rename <title>.", RenameAsync),
        new("/copy", "Copy the last reply to the clipboard.", (_, token) => CopyAsync(token)),
        new("/clear", "Clear the window. The chat is kept.", (_, _) => ClearAsync()),
        new("/compact", "Summarize the earlier messages now, to make room.", (_, token) => CompactAsync(token)),
        new("/exit", "Leave the chat. The service keeps running.", (_, _) => Task.FromResult(false)),
    ];

    /// <returns>Whether the chat goes on.</returns>
    private async Task<bool> RunCommandAsync(string name, string arguments, CancellationToken cancellationToken)
    {
        if (Commands().FirstOrDefault(command => command.Name == name) is { } known)
        {
            return await known.RunAsync(arguments, cancellationToken);
        }

        await screen.NoticeAsync($"(There is no command {name}. /help lists the commands.)");
        return true;
    }

    private async Task<bool> ShowHelpAsync()
    {
        foreach (var command in Commands())
        {
            await screen.CommandAsync(command.Name, command.Description);
        }

        await screen.HintAsync("At a terminal, Shift+Enter starts a new line and the up arrow recalls earlier messages.");
        await screen.HintAsync("There, Ctrl+C or Esc cancels a reply as it arrives.");
        await screen.HintAsync("Start a line with a space to send a message that begins with a slash.");
        return true;
    }

    private async Task<bool> ResumeAsync(string which, CancellationToken cancellationToken)
    {
        if (which.Length == 0)
        {
            var recent = await service.ListConversationsAsync(ArchiveFilters.Exclude, query: null, RecentChats, cancellationToken);
            if (recent.Count == 0)
            {
                await screen.NoticeAsync("(There are no earlier chats.)");
                return true;
            }

            if (choose is not null)
            {
                var picked = await choose("Carry on with which chat?", [.. recent.Select(chat => ChatListing.Lines([chat], service.Zone).First())], cancellationToken);
                if (picked < 0)
                {
                    await screen.HintAsync("(Nothing changed.)");
                    return true;
                }

                return await ResumeAsync(recent[picked].Id.ToString(), cancellationToken);
            }

            foreach (var line in ChatListing.Lines(recent, service.Zone))
            {
                await screen.LineAsync(line);
            }

            await screen.HintAsync("/resume <id> carries on with one of them.");
            return true;
        }

        try
        {
            await OpenAsync(await ChatListing.FindAsync(service, which, cancellationToken), cancellationToken);
        }
        catch (ServiceException problem)
        {
            await screen.NoticeAsync($"({problem.Message})");
        }

        return true;
    }

    // A new conversation, which carries on from here. A space chat is worked where the service puts it: the folder the
    // space names, or else the space's files.
    private async Task<Conversation> StartAsync(SpaceInfo? inSpace, Guid? agentId, CancellationToken cancellationToken)
    {
        var created = await service.CreateConversationAsync(
            inSpace is null && !remote ? workingDirectory : null, cancellationToken, agentId, inSpace?.Id);
        _conversationId = created.Id;
        _space = inSpace;
        _seen = 0;
        return created;
    }

    // Where a new conversation of a space works and who answers it.
    private async Task<string> DetailsAsync(Conversation created, CancellationToken cancellationToken)
    {
        var folder = created.WorkingDirectory is null ? "" : $", working in {created.WorkingDirectory}";
        var chosen = created.AgentId is null
            ? null
            : (await service.ListAgentsAsync(cancellationToken, _space!.Id)).Items.FirstOrDefault(listed => listed.Id == created.AgentId);
        return folder + (chosen is null ? "" : $", with the agent {chosen.Name}");
    }

    // A chat stays in its space for good, so another space means another chat.
    private async Task<bool> SpaceAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            if (name.Length == 0 && choose is not null && (await service.ListSpacesAsync(cancellationToken)) is { Items.Count: > 0 } listed)
            {
                var picked = await choose("Start a new chat in which space?", ["(no space)", .. listed.Items.Select(space => $"{space.Name}  {space.Description}")], cancellationToken);
                if (picked < 0)
                {
                    await screen.HintAsync("(Nothing changed.)");
                    return true;
                }

                return await SpaceAsync(picked == 0 ? SpaceListing.None : listed.Items[picked - 1].Name, cancellationToken);
            }

            if (name.Length == 0)
            {
                foreach (var line in SpaceListing.Lines(await service.ListSpacesAsync(cancellationToken)))
                {
                    await screen.LineAsync(line);
                }

                await screen.HintAsync($"/space <name> starts a new chat in that space, and /space {SpaceListing.None} one in no space.");
            }
            else if (name == SpaceListing.None)
            {
                await StartAsync(inSpace: null, agentId: null, cancellationToken);
                await screen.NoticeAsync("(A new chat in no space.)");
            }
            else
            {
                var created = await StartAsync(await SpaceListing.FindAsync(service, name, cancellationToken), agentId: null, cancellationToken);
                await screen.NoticeAsync($"(A new chat in the space {name}{await DetailsAsync(created, cancellationToken)}.)");
            }
        }
        catch (ServiceException problem)
        {
            await screen.NoticeAsync($"({problem.Message})");
        }

        return true;
    }

    // A chat keeps its agent for good, so another agent means another chat.
    private async Task<bool> AgentAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            if (name.Length == 0 && choose is not null && (await service.ListAgentsAsync(cancellationToken, _space?.Id)) is { Items.Count: > 0 } listed)
            {
                var picked = await choose("Start a new chat with which agent?", [.. listed.Items.Select(agent => $"{agent.Name}{(agent.Orchestrator ? " (lead)" : "")}  {agent.Description}")], cancellationToken);
                if (picked < 0)
                {
                    await screen.HintAsync("(Nothing changed.)");
                    return true;
                }

                return await AgentAsync(listed.Items[picked].Name, cancellationToken);
            }

            if (name.Length == 0)
            {
                foreach (var line in AgentListing.Lines(await service.ListAgentsAsync(cancellationToken, _space?.Id)))
                {
                    await screen.LineAsync(line);
                }

                await screen.HintAsync("/agent <name> starts a new chat with that agent.");
                return true;
            }

            var chosen = await AgentListing.FindAsync(service, name, cancellationToken, _space?.Id);
            var target = _space ?? (chosen.Space is null ? null : await SpaceListing.FindAsync(service, chosen.Space, cancellationToken));
            await StartAsync(target, chosen.Id, cancellationToken);
            await screen.NoticeAsync(target is null
                ? $"(A new chat with the agent {chosen.Name}.)"
                : $"(A new chat in the space {target.Name} with the agent {chosen.Name[(chosen.Name.IndexOf(':') + 1)..]}.)");
        }
        catch (ServiceException problem)
        {
            await screen.NoticeAsync($"({problem.Message})");
        }

        return true;
    }

    // Attaches the image to the next message. A file called clear is attached as ./clear.
    private async Task<bool> ImageAsync(string arguments, CancellationToken cancellationToken)
    {
        var path = arguments.Trim().Trim('"');
        if (path == "clear")
        {
            _images.Clear();
            await screen.HintAsync("(No images are attached.)");
        }
        else if (path.Length == 0)
        {
            await screen.HintAsync(_images.Count == 0
                ? "(No images are attached. /image <path> attaches one to your next message.)"
                : $"(Attached to your next message: {string.Join(", ", _images.Select(image => image.Name))}.)");
        }
        else if (_images.Count == ImageRules.MostPerMessage)
        {
            await screen.NoticeAsync($"(A message may carry at most {ImageRules.MostPerMessage} images.)");
        }
        else if (await ReadImageAsync(path, cancellationToken) is { } image)
        {
            _images.Add(image);
            await screen.HintAsync($"(Attached {image.Name}. {_images.Count} of {ImageRules.MostPerMessage} will go with your next message.)");
        }

        return true;
    }

    // The file as an image to send, or a notice of why it cannot be.
    private async Task<(string Name, ImageInput Input)?> ReadImageAsync(string path, CancellationToken cancellationToken)
    {
        var full = Path.GetFullPath(path, workingDirectory);
        try
        {
            if (new FileInfo(full) is not { Exists: true } file)
            {
                await screen.NoticeAsync($"(There is no file {full}.)");
                return null;
            }

            if (file.Length > ImageRules.MostBytes)
            {
                await screen.NoticeAsync($"({file.Name} is larger than {ImageRules.MostBytes / (1024 * 1024)} MB.)");
                return null;
            }

            var bytes = await File.ReadAllBytesAsync(full, cancellationToken);
            if (ImageRules.MediaTypeOf(bytes) is not { } type)
            {
                await screen.NoticeAsync($"({file.Name} is not a PNG, JPEG, GIF or WebP file.)");
                return null;
            }

            return (file.Name, new ImageInput(type, Convert.ToBase64String(bytes)));
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            await screen.NoticeAsync($"(Could not read {full}: {problem.Message})");
            return null;
        }
    }

    // A command of the chat comes before a skill of the same name.
    private async Task<SkillInfo?> FindSkillAsync(string name, CancellationToken cancellationToken)
    {
        if (Commands().Any(command => command.Name == name))
        {
            return null;
        }

        try
        {
            return (await service.ListSkillsAsync(cancellationToken, _space?.Id)).Items.FirstOrDefault(skill => skill.Name == name[1..]);
        }
        catch (ServiceException problem)
        {
            await screen.NoticeAsync($"({problem.Message})");
            return null;
        }
    }

    // Said to the model as a message, so that what was asked is what the chat keeps, and the skill is loaded as a tool call.
    private static string SkillRequest(string skill, string arguments) =>
        $"Use the skill {skill} now: call load_skill with that name first, then follow it."
        + (arguments.Length == 0 ? "" : $" What it is for this time: {arguments}");

    private async Task<bool> DetailsAsync(string words)
    {
        _details = words switch
        {
            "on" => true,
            "off" => false,
            _ => !_details,
        };
        await screen.HintAsync(_details ? "(Tool calls are shown as the model made them.)" : "(Tool calls are summed up in a line.)");
        return true;
    }

    private async Task<bool> NewAsync(CancellationToken cancellationToken)
    {
        await StartAsync(_space, agentId: null, cancellationToken);
        await screen.NoticeAsync(_space is null ? "(A new chat.)" : $"(A new chat in the space {_space.Name}.)");
        await ShowStatusAsync(cancellationToken, reloadCompletions: false);
        return true;
    }

    private async Task<bool> RenameAsync(string title, CancellationToken cancellationToken)
    {
        if (title.Length == 0)
        {
            await screen.HintAsync("/rename <title> gives this chat a title of up to 200 characters.");
            return true;
        }

        try
        {
            await service.UpdateConversationAsync(_conversationId, new UpdateConversationRequest(Title: title), cancellationToken);
            await screen.HintAsync("(The chat is renamed.)");
            await ShowStatusAsync(cancellationToken, reloadCompletions: false);
        }
        catch (ServiceException problem)
        {
            await screen.NoticeAsync($"({problem.Message})");
        }

        return true;
    }

    private async Task<bool> CopyAsync(CancellationToken cancellationToken)
    {
        var last = (await service.GetConversationAsync(_conversationId, cancellationToken)).Messages
            .LastOrDefault(message => message.Role == MessageRoles.Assistant && message.Content.Length > 0);
        if (last is null)
        {
            await screen.NoticeAsync("(There is no reply to copy yet.)");
        }
        else if (last.Content.Length > MostCopied)
        {
            await screen.NoticeAsync($"(The last reply is longer than {MostCopied:N0} characters, which is more than terminals take. Select it with the mouse.)");
        }
        else if (!screen.Copy(last.Content))
        {
            await screen.NoticeAsync("(Copying works at a terminal only.)");
        }
        else
        {
            await screen.HintAsync($"(Copied the last reply, {last.Content.Length:N0} characters. A terminal may ask you to allow it.)");
        }

        return true;
    }

    private Task<bool> ClearAsync()
    {
        screen.Clear();
        return Task.FromResult(true);
    }

    // Said when the chat is left, so that it can be found again.
    private async Task GoodbyeAsync()
    {
        if (screen.IsLive && _seen > 0)
        {
            await screen.HintAsync($"Resume this chat with: enkidu chat --resume {ChatListing.ShortId(_conversationId)}");
        }
    }

    // The version that is told in the greeting: the release, without the commit it was built from.
    internal static string Version() =>
        typeof(ChatSession).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion.Split('+')[0] ?? "";

    private async Task<bool> CompactAsync(CancellationToken cancellationToken)
    {
        try
        {
            var done = await service.CompactAsync(_conversationId, cancellationToken);
            await screen.NoticeAsync(done.Compacted ? $"({Summarized(done.Turns, done.TokensBefore, done.TokensAfter, toMakeRoom: false)})" : "(There is nothing to summarize yet.)");
        }
        catch (ServiceException problem)
        {
            await screen.NoticeAsync($"({problem.Message})");
        }

        return true;
    }

    private static string Summarized(int turns, int before, int after, bool toMakeRoom) =>
        $"Summarized {turns} earlier {(turns == 1 ? "turn" : "turns")}{(toMakeRoom ? " to make room" : "")}: about {before} tokens down to {after}.";

    private async Task<bool> SkillsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var skills = await service.ListSkillsAsync(cancellationToken, _space?.Id);
            foreach (var line in SkillListing.Lines(skills))
            {
                await screen.LineAsync(line);
            }

            if (skills.Items.Count > 0)
            {
                await screen.HintAsync("/<skill-name> [arguments] runs one.");
            }
        }
        catch (ServiceException problem)
        {
            await screen.NoticeAsync($"({problem.Message})");
        }

        return true;
    }

    private async Task<bool> ToolsAsync(CancellationToken cancellationToken)
    {
        try
        {
            foreach (var line in ToolListing.Lines(await service.ListToolsAsync(cancellationToken, _space?.Id)))
            {
                await screen.LineAsync(line);
            }
        }
        catch (ServiceException problem)
        {
            await screen.NoticeAsync($"({problem.Message})");
        }

        return true;
    }

    private async Task<bool> ModelAsync(string text, CancellationToken cancellationToken)
    {
        try
        {
            await ChooseModelAsync(text, cancellationToken);
        }
        catch (ServiceException problem)
        {
            await screen.NoticeAsync($"({problem.Message})");
        }

        return true;
    }

    private async Task ChooseModelAsync(string text, CancellationToken cancellationToken)
    {
        var (words, level) = ModelListing.SplitLevel(text);
        var list = await service.ListModelsAsync(query: null, 1000, cancellationToken);
        var chat = (await service.GetConversationAsync(_conversationId, cancellationToken)).Summary;
        var current = chat.Model ?? list.DefaultModel;
        var matches = words.Length == 0 ? list.Items : ModelListing.Matching(list.Items, words);

        string? model = null;
        var picking = false;
        if (words.Length > 0 && ModelListing.Exact(matches, words) is { } exact)
        {
            model = exact.Id;
        }
        else if (words.Length > 0 || (level is null && choose is not null))
        {
            if (matches.Count == 0)
            {
                await screen.NoticeAsync($"(No model matches \"{words}\". \"enkidu models\" lists them.)");
                return;
            }

            if (choose is null)
            {
                await ShowMatchesAsync(matches, list.DefaultModel, current);
                return;
            }

            picking = true;
            var lines = ModelListing.Lines(matches, list.DefaultModel, current).ToArray();
            var picked = await choose("Model for this chat (type to narrow the list)", ["(keep " + current + ")", .. lines], cancellationToken);
            if (picked < 0)
            {
                await screen.HintAsync("(Nothing changed.)");
                return;
            }

            model = picked == 0 ? null : matches[picked - 1].Id;
        }
        else if (level is null)
        {
            await ShowChoiceAsync(chat, list.DefaultModel, cancellationToken);
            return;
        }

        // The level is asked for after the model, from the levels that model allows.
        if (picking && level is null && choose is not null && list.Items.FirstOrDefault(info => info.Id == (model ?? current)) is { Reasoning.Levels.Count: > 0 } info)
        {
            var labels = new[] { "(the model's own default)" }.Concat(info.Reasoning.Levels).ToArray();
            var picked = await choose($"Reasoning for {info.Id}", labels, cancellationToken);
            level = picked switch
            {
                < 0 => null,
                0 => ModelListing.DefaultWord,
                _ => info.Reasoning.Levels[picked - 1],
            };
        }

        if (model is null && level is null)
        {
            await screen.HintAsync("(Nothing changed.)");
            return;
        }

        await ApplyAsync(model, level is null ? null : ModelListing.ForService(level), cancellationToken);
    }

    private async Task ShowChoiceAsync(ConversationSummary chat, string defaultModel, CancellationToken cancellationToken)
    {
        await screen.LineAsync($"Model: {chat.Model ?? defaultModel}{(chat.Model is null ? " (the default)" : "")}");
        await screen.LineAsync($"Reasoning: {chat.Reasoning ?? "the model's own default"}");
        await screen.HintAsync("/model <words> lists the models that match. /model <id> chooses one, and /model <id> <level> a level too.");
        await screen.HintAsync($"Levels: {string.Join(", ", ReasoningLevels.All)}, or {ModelListing.DefaultWord} for the model's own. /model <level> changes only that.");
    }

    private async Task ShowMatchesAsync(IReadOnlyList<ModelInfo> matches, string defaultModel, string current)
    {
        foreach (var line in ModelListing.Lines(matches.Take(MostModelsShown), defaultModel, current))
        {
            await screen.LineAsync(line);
        }

        if (matches.Count > MostModelsShown)
        {
            await screen.HintAsync($"({matches.Count - MostModelsShown} more. Add words to narrow the list.)");
        }

        await screen.HintAsync("/model <id> chooses one, with a level after it if you want one.");
    }

    // The model is used from the next message on.
    private async Task ApplyAsync(string? model, string? reasoning, CancellationToken cancellationToken)
    {
        var chat = await service.UpdateConversationAsync(
            _conversationId, new UpdateConversationRequest(Model: model, Reasoning: reasoning), cancellationToken);
        await screen.HintAsync(
            $"(Model: {chat.Model ?? "the default"}, reasoning: {chat.Reasoning ?? "the model's own default"}. From the next message.)");
        await ShowStatusAsync(cancellationToken);
    }

    // The line under the box and the title of the window. Only where there is a box to put them in.
    private async Task ShowStatusAsync(CancellationToken cancellationToken, bool reloadCompletions = true)
    {
        if (!screen.IsLive)
        {
            return;
        }

        try
        {
            var detail = await service.GetConversationAsync(_conversationId, cancellationToken);
            var chat = detail.Summary;
            var model = chat.Model ?? (await service.ListModelsAsync(query: null, 1, cancellationToken)).DefaultModel;
            // The provider and the maker are in the id; what a person knows the model by is the last part.
            var parts = new List<string>
            {
                model[(model.LastIndexOfAny([':', '/']) + 1)..],
                $"reasoning {chat.Reasoning ?? "default"}",
            };
            if (detail.Context is { Tokens: > 0, Window: > 0 } context)
            {
                var percent = 100.0 * context.Tokens / context.Window;
                parts.Add(percent < 1 ? "context <1%" : $"context {Math.Round(percent):0}%");
            }

            if (await ChatCostAsync(chat, cancellationToken) is { } cost)
            {
                parts.Add(cost < 0.1 ? $"${cost:0.000}" : $"${cost:0.00}");
            }

            if (_space is not null)
            {
                parts.Add($"space {_space.Name}");
            }

            if (chat.AgentId is { } agentId && _agents.FirstOrDefault(agent => agent.Id == agentId) is { } agent)
            {
                parts.Add($"agent {agent.Name[(agent.Name.IndexOf(':') + 1)..]}");
            }

            screen.Status(string.Join(" · ", parts));
            screen.Title(chat.Title is { Length: > 0 } title ? $"{title} - Enkidu" : "Enkidu");
            if (reloadCompletions)
            {
                _skills = (await service.ListSkillsAsync(cancellationToken, _space?.Id)).Items;
                _agents = (await service.ListAgentsAsync(cancellationToken, _space?.Id)).Items;
                _spaces = (await service.ListSpacesAsync(cancellationToken)).Items;
                screen.UseCompleter(Complete);
            }
        }
        catch (Exception exception) when (exception is ServiceException or HttpRequestException)
        {
            // The status and the completions are conveniences; the chat goes on without them.
        }
    }

    // What this chat has cost so far, when every call of it was priced.
    private async Task<double?> ChatCostAsync(ConversationSummary chat, CancellationToken cancellationToken)
    {
        var report = await service.GetUsageAsync(UsageDimensions.Chat, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(chat.CreatedAt, service.Zone).DateTime), cancellationToken);
        return report.Groups.FirstOrDefault(group => group.Key == chat.Id.ToString()) is { UnpricedCalls: 0 } spent ? spent.CostUsd : null;
    }

    // What the text of the box, which starts with a slash, can be completed to: a command or skill while its name is
    // typed, then an argument for the few commands that take a name.
    private IReadOnlyList<Suggestion> Complete(string typed)
    {
        var space = typed.IndexOf(' ');
        if (space < 0)
        {
            var commands = Commands().Select(command => new Suggestion(command.Name + " ", command.Name, command.Description));
            var skills = _skills
                .Where(skill => Commands().All(command => command.Name != "/" + skill.Name))
                .Select(skill => new Suggestion($"/{skill.Name} ", $"/{skill.Name}", skill.Description));
            return [.. commands.Concat(skills).Where(item => item.Label.StartsWith(typed, StringComparison.OrdinalIgnoreCase))];
        }

        var name = typed[..space];
        var word = typed[(space + 1)..];
        IEnumerable<Suggestion> options = name switch
        {
            "/agent" => _agents.Select(agent => new Suggestion($"/agent {agent.Name}", agent.Name, agent.Description)),
            "/space" => _spaces
                .Select(listed => new Suggestion($"/space {listed.Name}", listed.Name, listed.Description))
                .Append(new Suggestion($"/space {SpaceListing.None}", SpaceListing.None, "Start a new chat in no space.")),
            "/details" => [new Suggestion("/details on", "on", "Show the tool calls as the model made them."), new Suggestion("/details off", "off", "Sum the tool calls up in a line.")],
            _ => [],
        };
        return [.. options.Where(item => item.Label.StartsWith(word, StringComparison.OrdinalIgnoreCase))];
    }

    // Shows what was said, and the reply still being written if there is one, and carries on in that conversation.
    private async Task OpenAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        var chat = await service.GetConversationAsync(conversationId, cancellationToken);
        await screen.HintAsync($"Resuming: {chat.Summary.Title ?? chat.Summary.Preview ?? "an empty chat"}");
        if (!remote && chat.Summary.WorkingDirectory is { } folder && !string.Equals(folder, workingDirectory, StringComparison.OrdinalIgnoreCase))
        {
            await screen.HintAsync($"(Its tools work in {folder}, not here.)");
        }

        // The turn still being answered is shown as it is replayed, with what it asked and was asked.
        var replayed = chat.Active?.TurnId;
        foreach (var message in chat.Messages.Where(message => message.TurnId != replayed || message.Role == MessageRoles.User))
        {
            await ShowStoredAsync(message, cancellationToken);
        }

        _space = null;
        if (chat.Summary.SpaceId is { } spaceId)
        {
            _space = (await service.ListSpacesAsync(cancellationToken)).Items.FirstOrDefault(listed => listed.Id == spaceId);
            await screen.HintAsync(_space is null
                ? "(Its space can no longer be read, so nothing of it applies and no tool runs without your yes.)"
                : $"(Space: {_space.Name}.)");
        }

        if (chat.Summary.AgentId is { } agentId)
        {
            var known = (await service.ListAgentsAsync(cancellationToken)).Items.FirstOrDefault(listed => listed.Id == agentId);
            await screen.HintAsync(known is null
                ? "(Its agent can no longer be read, so the lead agent answers and no tool runs without your yes.)"
                : $"(Agent: {known.Name}.)");
        }

        if (chat.Summary.Model is not null || chat.Summary.Reasoning is not null)
        {
            await screen.HintAsync(
                $"(Model: {chat.Summary.Model ?? "the default"}, reasoning: {chat.Summary.Reasoning ?? "the model's own default"}.)");
        }

        _conversationId = conversationId;
        _seen = chat.LastEventSeq;
        await ShowStatusAsync(cancellationToken);
        if (chat.Active is { } active)
        {
            _seen = await ShowReplyAsync(conversationId, active.FollowAfter, cancellationToken);
        }
    }

    private async Task ShowStoredAsync(StoredMessage message, CancellationToken cancellationToken)
    {
        switch (message.Role)
        {
            case MessageRoles.User:
                await screen.UserAsync(message.Content);
                foreach (var image in message.Images ?? [])
                {
                    await screen.HintAsync($"[image: {image.MediaType}]");
                }

                break;

            case MessageRoles.Assistant:
                if (message.Content.Length > 0)
                {
                    await screen.ReplyAsync(message.Content.TrimEnd('\n'));
                }

                if (_details)
                {
                    foreach (var call in message.ToolCalls ?? [])
                    {
                        await screen.HintAsync($"({call.Name} {OnOneLine(call.Arguments)})");
                    }
                }
                else if (message.ToolCalls is { Count: > 0 } calls)
                {
                    await screen.HintAsync($"{screen.DoneMark} {ToolActivity.Summary(calls.Select(call => ToolActivity.Of(call.Name, call.Arguments)))}");
                }

                break;

            default:
                if (message.Failed)
                {
                    var what = _details || message.Tool is null ? message.Tool : ToolActivity.Of(message.Tool, "{}").Active;
                    await screen.NoticeAsync($"({what} failed: {OnOneLine(message.Content)})");
                }

                break;
        }
    }

    /// <summary>
    /// Writes the replies and tool calls of the turn that follows event <paramref name="after"/>, and puts its
    /// requests for approval to the user.
    /// </summary>
    /// <returns>The number of the event that ended the turn.</returns>
    private async Task<long> ShowReplyAsync(Guid conversationId, long after, CancellationToken cancellationToken)
    {
        // What has been shown of the message being written. A turn that calls tools has several.
        var shown = new StringBuilder();
        // A question is asked beside the following, since it can be settled while the user thinks about it.
        CancellationTokenSource? settled = null;
        var asking = Task.FromResult(false);
        screen.BeginReply();
        screen.Working("Thinking");
        try
        {
            await foreach (var entry in service.FollowAsync(conversationId, after, cancellationToken))
            {
                // What the tools did is said once they are done, before whatever comes next.
                if (_finished.Count > 0 && entry.Type is not (EventTypes.ToolStarted or EventTypes.ToolCompleted or EventTypes.MessageCompleted))
                {
                    await ShowFinishedAsync();
                }

                switch (entry.Type)
                {
                    case EventTypes.MessageDelta:
                        screen.Working("Replying");
                        await ShowAsync(shown, entry.Data.Deserialize(Json.MessageDeltaData)!.Text, cancellationToken);
                        break;

                    case EventTypes.MessageCompleted:
                        // The full reply holds more than was shown when pieces were removed while the stream was down.
                        var reply = entry.Data.Deserialize(Json.MessageData)!.Content;
                        await ShowAsync(shown, reply[shown.Length..], cancellationToken);
                        await EndLineAsync(shown);
                        break;

                    case EventTypes.ToolStarted:
                        var call = entry.Data.Deserialize(Json.ToolStartedData)!;
                        var activity = ToolActivity.Of(call.Name, call.Arguments);
                        _calls[call.CallId] = activity;
                        screen.Working(activity.Active);
                        // A suggestion is shown by its own line, once it is in the list.
                        if (call.Name != "suggest" && _details)
                        {
                            await screen.HintAsync($"({call.Name} {OnOneLine(call.Arguments)})");
                        }

                        break;

                    case EventTypes.SuggestionCreated:
                        var suggested = entry.Data.Deserialize(Json.SuggestionCreatedData)!;
                        await screen.NoticeAsync(TerminalText.Clean($"Suggested: {suggested.Subject} (enkidu suggestions, {ChatListing.ShortId(suggested.SuggestionId)})"));
                        break;

                    case EventTypes.ToolCompleted:
                        screen.Working("Thinking");
                        var result = entry.Data.Deserialize(Json.ToolCompletedData)!;
                        _calls.Remove(result.CallId, out var did);
                        if (result.Failed)
                        {
                            await ShowFinishedAsync();
                            await screen.NoticeAsync($"({(_details || did is null ? result.Name : did.Active)} failed: {OnOneLine(result.Content)})");
                        }
                        else if (!_details && did is not null && result.Name != "suggest")
                        {
                            _finished.Add(did);
                        }

                        break;

                    case EventTypes.HandOffStarted:
                        var handed = entry.Data.Deserialize(Json.HandOffStartedData)!;
                        var inside = handed.Space is null ? "" : $" in the space {handed.Space}";
                        var worker = $"{handed.Agent} is working on it{inside}";
                        if (handed.Kind == ConversationKinds.SubAgent)
                        {
                            _subAgents.Add(handed.ConversationId);
                            worker = "a sub-agent is working on it";
                        }

                        await screen.HintAsync(TerminalText.Clean($"({worker}, in chat {ChatListing.ShortId(handed.ConversationId)})"));
                        break;

                    case EventTypes.ContextCompacted:
                        // One the user asked for was already reported by the command.
                        var compacted = entry.Data.Deserialize(Json.ContextCompactedData)!;
                        if (compacted.TurnId is not null)
                        {
                            await screen.NoticeAsync($"({Summarized(compacted.Turns, compacted.TokensBefore, compacted.TokensAfter, toMakeRoom: true)})");
                        }

                        break;

                    case EventTypes.ApprovalRequested:
                        var request = entry.Data.Deserialize(Json.ApprovalRequestedData)!;
                        settled = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        asking = AskAsync(conversationId, request, settled.Token, cancellationToken);
                        break;

                    case EventTypes.ApprovalResolved:
                        var resolved = entry.Data.Deserialize(Json.ApprovalResolvedData)!;
                        if (!await WithdrawAsync())
                        {
                            // The question's line is still open.
                            await screen.LineAsync();
                            if (resolved.Status != ApprovalStatuses.Expired)
                            {
                                var how = (resolved.Kind == PendingKinds.Question, resolved.Status == ApprovalStatuses.Approved) switch
                                {
                                    (true, true) => "Answered",
                                    (true, false) => "Left unanswered",
                                    (false, true) => "Allowed",
                                    (false, false) => "Declined",
                                };
                                await screen.NoticeAsync($"({how} from elsewhere.)");
                            }
                        }

                        break;

                    case EventTypes.TurnCompleted:
                        await EndLineAsync(shown);
                        var ended = entry.Data.Deserialize(Json.TurnCompletedData)!;
                        if (ended.Status == TurnStatuses.Failed)
                        {
                            var reason = ended.Error?.Message ?? "The service log has the details.";
                            await screen.FailureAsync($"(The reply failed. {reason})");
                        }
                        else if (ended.Status == TurnStatuses.Interrupted)
                        {
                            await screen.NoticeAsync("(The reply was interrupted.)");
                        }

                        return entry.Seq;
                }
            }
        }
        finally
        {
            screen.EndReply();
            screen.Working(null);
            using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await ShowStatusAsync(quick.Token, reloadCompletions: false);
            }
            catch (OperationCanceledException)
            {
                // A service that does not answer in time leaves the status as it was.
            }

            _finished.Clear();
            _calls.Clear();
            await WithdrawAsync();
        }

        throw new UnreachableException("Following ends only by failing.");

        // Stops asking, and says whether the user's own answer was the one taken.
        async Task<bool> WithdrawAsync()
        {
            if (settled is null)
            {
                return false;
            }

            await settled.CancelAsync();
            try
            {
                return await asking;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            finally
            {
                settled.Dispose();
                settled = null;
            }
        }
    }

    private async Task ShowFinishedAsync()
    {
        if (_finished.Count == 0)
        {
            return;
        }

        await screen.HintAsync($"{screen.DoneMark} {ToolActivity.Summary(_finished)}");
        _finished.Clear();
    }

    private bool FromSubAgent(ApprovalRequestedData request) => request.HandedTo is { } from && _subAgents.Contains(from);

    // A diff or a command takes several lines, each shown as it is with only what could hide the rest made visible.
    private async Task ShowRequestAsync(ApprovalRequestedData request)
    {
        // Named when it is not the agent the user is talking to that asks.
        var asker = request.Agent is null ? "" : FromSubAgent(request) ? ", for a sub-agent" : $", for {TerminalText.Clean(request.Agent)}";
        var head = request.Tool == ApprovalTools.AskUser
            ? $"{(request.Agent is null ? "The agent" : FromSubAgent(request) ? "A sub-agent" : TerminalText.Clean(request.Agent))} asks you"
            : $"{request.Tool} asks for your approval{asker}";
        string[] lines = [.. request.Summary.Split('\n'), .. NumberedOptions.Lines(request.Choices)];
        if (screen.IsLive)
        {
            screen.Panel(head, [.. lines.Select(line => TerminalText.Reveal(line.Replace("\t", "    ")))]);
            return;
        }

        if (lines.Length == 1)
        {
            await screen.NoticeAsync($"({head}: {TerminalText.Reveal(request.Summary)})");
            return;
        }

        await screen.NoticeAsync($"({head}:)");
        foreach (var line in lines)
        {
            await screen.LineAsync($"  {TerminalText.Reveal(line.Replace("\t", "    "))}");
        }
    }

    /// <returns>Whether the user's answer was taken.</returns>
    private async Task<bool> AskAsync(
        Guid conversationId, ApprovalRequestedData request, CancellationToken settled, CancellationToken cancellationToken)
    {
        await ShowRequestAsync(request);
        var question = request.Tool == ApprovalTools.AskUser;
        var span = request.Agent is null ? "chat" : FromSubAgent(request) ? "sub-agent" : "hand-off";
        var dot = screen.Dot;
        await screen.HintAsync(question
            ? request.Choices switch
            {
                null => "type your answer, or /skip to leave it unanswered",
                { Several: true } => "type numbers such as 1,2, or an answer of your own, or /skip to leave it unanswered",
                _ => "type a number, or an answer of your own, or /skip to leave it unanswered",
            }
            : screen.IsLive
                ? request.CanGrant
                    ? $"y yes {dot} n no {dot} a yes, and do not ask about {request.Tool} again in this {span}"
                    : $"y yes {dot} n no {dot} this is asked about every time"
                : request.CanGrant
                    ? $"y = yes, n = no, a = yes, and do not ask about {request.Tool} again in this {span}"
                    : "y = yes, n = no (this is asked about every time)");
        while (true)
        {
            var typed = await answer(settled);
            if (typed is null)
            {
                await screen.LineAsync();
                await screen.NoticeAsync(question
                    ? "(There is no more input, so the question is left unanswered.)"
                    : "(There is no more input, so the call is declined.)");
            }

            var (decision, words) = question ? Reply(typed, request.Choices) : (Decision(typed, request.CanGrant), null);
            if (decision is null)
            {
                continue;
            }

            try
            {
                // Once given, an answer is sent even if the question is being settled just then.
                return await service.AnswerApprovalAsync(conversationId, request.ApprovalId, decision, cancellationToken, words);
            }
            catch (Exception problem) when (problem is ServiceException or HttpRequestException)
            {
                await screen.NoticeAsync($"(The answer could not be sent. {problem.Message})");
                await Task.Delay(BeforeAskingAgain, settled);
            }
        }
    }

    private static string? Decision(string? typed, bool canGrant) => typed is null ? ApprovalAnswers.No : typed.Trim().ToLowerInvariant() switch
    {
        "y" or "yes" => ApprovalAnswers.Yes,
        "n" or "no" => ApprovalAnswers.No,
        "a" or "always" when canGrant => ApprovalAnswers.YesForChat,
        _ => null,
    };

    // Whatever is typed answers a question, but a blank line, which is more likely a slip of the key, and what is too long to be sent.
    private static (string? Decision, string? Words) Reply(string? typed, QuestionChoices? choices) => typed?.Trim() switch
    {
        null or "/skip" => (ApprovalAnswers.No, null),
        { Length: 0 } or { Length: > ApprovalAnswers.LongestReply } => (null, null),
        var words => (ApprovalAnswers.Reply, NumberedOptions.Answer(choices, words)),
    };

    private async Task ShowAsync(StringBuilder shown, string text, CancellationToken cancellationToken)
    {
        // Counted as received, so that it lines up with the finished reply.
        shown.Append(text);
        await screen.WriteAsync(text, cancellationToken);
    }

    private async Task EndLineAsync(StringBuilder shown)
    {
        // Models often end what they say before a call with a line break of their own.
        if (shown.Length > 0 && shown[^1] != '\n')
        {
            await screen.LineAsync();
        }

        shown.Clear();
    }

    private static string OnOneLine(string text)
    {
        var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= ShownArguments ? line : line[..ShownArguments] + "...";
    }

    /// <param name="Name">What is typed, with its slash.</param>
    /// <param name="Description">What it does, as <c>/help</c> says it.</param>
    /// <param name="RunAsync">Does it, given what was typed after the name, and answers whether the chat goes on.</param>
    private sealed record SlashCommand(string Name, string Description, Func<string, CancellationToken, Task<bool>> RunAsync);
}

/// <summary>The model and reasoning level a chat asked for on the command line; null leaves each as it is.</summary>
/// <param name="Reasoning">One of the levels, or the empty text for the model's own default.</param>
internal sealed record ChatChoice(string? Model, string? Reasoning);
