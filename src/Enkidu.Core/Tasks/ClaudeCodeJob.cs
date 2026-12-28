using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Enkidu.Contracts;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tasks;

/// <summary>
/// Does a task with the claude-code runner: runs the claude program in the task's folder under the user's own Claude Code
/// settings, writes what it does into the run's chat, and answers its permission questions by asking the user, as any
/// other question about a call is asked.
/// </summary>
/// <param name="executable">Gives the program's path, as it is now.</param>
/// <param name="stateFolder">Holds the file that tells the program where to ask its questions.</param>
/// <param name="schemas">Where the permission tool is offered, under a token that only this job knows.</param>
/// <param name="toolsAddress">Gives the address of the MCP endpoint that serves <paramref name="schemas"/>.</param>
/// <param name="conversations">Where the job's chat is written.</param>
/// <param name="approvals">Asks the user about each call the program wants permission for.</param>
/// <param name="usage">Told what a job that ended in failure had cost, as the turn that records what a good one cost is not completed.</param>
/// <param name="secrets">Whose values are kept out of what the job writes into its chat.</param>
/// <param name="secretsFolder">Where the keys and the vault are, which the program is told not to read.</param>
public sealed class ClaudeCodeJob(
    Func<string> executable,
    string stateFolder,
    ToolSchemas schemas,
    Func<Uri> toolsAddress,
    ConversationStore conversations,
    ApprovalBroker approvals,
    UsageLog usage,
    Secrets secrets,
    string secretsFolder)
{
    /// <summary>The model a job's turn is recorded under, as it is the program's own choice of model that does the work.</summary>
    public const string ModelName = ClaudeCodeModel.ProviderName + ":claude-code";

    private const string PermissionTool = "approve";

    // How long past the wait for an answer the program is told to wait on a call, so that Enkidu's own limit comes first.
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(10);

    private static readonly ToolDefinition Approve = new(
        PermissionTool,
        "Decides whether a tool call may go ahead.",
        JsonDocument.Parse(
            """{"type":"object","properties":{"tool_name":{"type":"string"},"input":{"type":"object"},"tool_use_id":{"type":"string"}},"required":["tool_name","input"]}""").RootElement.Clone());

    /// <summary>
    /// Runs the job and completes its turn with what the program said last.
    /// </summary>
    /// <param name="task">The task, whose prompt is given to the program and whose folder it works in.</param>
    /// <param name="conversationId">The run's chat.</param>
    /// <param name="turnId">The turn that holds the prompt, already started.</param>
    /// <param name="budgetUsd">What the program is told it may spend; null for no limit.</param>
    /// <param name="hold">How long a question about a call may wait for an answer.</param>
    /// <exception cref="ModelException">The program could not do the job, or spent what it was allowed.</exception>
    public async Task RunAsync(
        TaskDefinition task, Guid conversationId, Guid turnId, double? budgetUsd, TimeSpan hold, CancellationToken cancellationToken)
    {
        var program = executable();
        var declined = new ConcurrentDictionary<string, string>();
        using var offered = schemas.Offer([Approve], (_, arguments, token) => AskAsync(conversationId, turnId, arguments, declined, token));
        OwnerOnlyDirectory.Create(stateFolder);
        var configFile = Path.Combine(stateFolder, $"job-{Guid.NewGuid():N}.json");
        using var process = new Process { StartInfo = StartInfo(program, task.Folder!, configFile, DenyReading(secretsFolder), budgetUsd, hold) };
        var errors = new StringBuilder();
        process.ErrorDataReceived += (_, line) =>
        {
            lock (errors)
            {
                if (errors.Length < 300 && line.Data is not null)
                {
                    errors.Append(line.Data).Append(' ');
                }
            }
        };

        var started = false;
        try
        {
            await File.WriteAllTextAsync(configFile, ClaudeCodeModel.ToolsConfig(toolsAddress(), offered.Token), new UTF8Encoding(false), cancellationToken);
            try
            {
                process.Start();
            }
            catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException)
            {
                throw new ModelException(
                    TurnErrorCodes.ProviderNotInstalled, $"The claude program at {program} could not be started.", innerException: exception);
            }

            started = true;
            process.BeginErrorReadLine();
            await WritePromptAsync(process, task.Prompt);
            await FollowAsync(process, conversationId, turnId, budgetUsd, errors, cancellationToken);
        }
        finally
        {
            if (started)
            {
                Stop(process);
                await Task.Run(() => process.WaitForExit(TimeSpan.FromSeconds(5)), CancellationToken.None);
            }

            File.Delete(configFile);
        }
    }

    /// <summary>
    /// Removes the files that a service which died left, of jobs and of replies: a reply's hold the system prompt and the
    /// conversation. Call at start, when no job or reply is going.
    /// </summary>
    public void RemoveLeftFiles()
    {
        if (Directory.Exists(stateFolder))
        {
            foreach (var pattern in new[] { "job-*.json", "prompt-*.txt", "tools-*.json", "*.jsonl" })
            {
                foreach (var file in Directory.GetFiles(stateFolder, pattern))
                {
                    File.Delete(file);
                }
            }
        }
    }

    // The user's own settings may let the program read anywhere. A rule that denies wins over any that allows.
    private static string DenyReading(string folder) => new JsonObject
    {
        ["permissions"] = new JsonObject
        {
            ["deny"] = new JsonArray([.. FileReach.WithReal([folder]).Select(path => (JsonNode)$"Read({FromRoot(path)}/**)")]),
        },
    }.ToJsonString();

    // Claude Code writes a path from the root with two slashes, and a Windows drive as a folder of that letter.
    private static string FromRoot(string folder)
    {
        var path = folder.Replace('\\', '/').TrimEnd('/');
        return path is [var drive, ':', .. var rest] ? $"//{char.ToLowerInvariant(drive)}{rest}" : $"/{path}";
    }

    private static ProcessStartInfo StartInfo(string program, string folder, string configFile, string settings, double? budgetUsd, TimeSpan hold)
    {
        var info = new ProcessStartInfo(program)
        {
            WorkingDirectory = folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        // The user's own settings and tools stay: this is the user's Claude Code, doing a job for them.
        foreach (var argument in new[]
        {
            "-p", "--output-format", "stream-json", "--verbose", "--permission-prompt-tool", $"mcp__enkidu__{PermissionTool}", "--mcp-config", configFile,
            "--settings", settings,
        })
        {
            info.ArgumentList.Add(argument);
        }

        if (budgetUsd is { } budget)
        {
            info.ArgumentList.Add("--max-budget-usd");
            info.ArgumentList.Add(budget.ToString("0.######", CultureInfo.InvariantCulture));
        }

        ClaudeCodeModel.ScrubEnvironment(info.Environment);
        // Without this the program gives up on a question after a minute, however long Enkidu is willing to wait. Timers
        // cannot be set past 2^31 milliseconds, which is a little under 25 days.
        info.Environment["MCP_TOOL_TIMEOUT"] = Math.Min((hold + Margin).TotalMilliseconds, int.MaxValue).ToString("0", CultureInfo.InvariantCulture);
        return info;
    }

    // The prompt goes in on the program's input, as it may be longer than a command line allows.
    private static async Task WritePromptAsync(Process process, string prompt)
    {
        try
        {
            await process.StandardInput.WriteAsync(prompt);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The program ended first, and what it said then is what is reported.
        }
    }

    // Writes what the program does into the chat as the turn's own steps, and ends the turn with the program's last words.
    private async Task FollowAsync(
        Process process, Guid conversationId, Guid turnId, double? budgetUsd, StringBuilder errors, CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        List<ToolCall> calls = [];
        Dictionary<string, string> names = [];
        while (await process.StandardOutput.ReadLineAsync(cancellationToken) is { } line)
        {
            if (ClaudeCodeModel.Parse(line) is not { } frame)
            {
                continue;
            }

            switch (ClaudeCodeModel.Str(frame["type"]))
            {
                // A program that cannot reach Enkidu cannot ask its permission questions, and would refuse every call.
                case "system" when ClaudeCodeModel.ToolsUnreachable(frame):
                    throw new ModelException(
                        TurnErrorCodes.ProviderError, "The claude program could not reach Enkidu to ask its permission questions.");

                case "assistant" when ClaudeCodeModel.Str(frame["message"]?["model"]) != "<synthetic>" && ClaudeCodeModel.ContentOf(frame) is { } blocks:
                    foreach (var block in blocks.OfType<JsonObject>())
                    {
                        switch (ClaudeCodeModel.Str(block["type"]))
                        {
                            case "text" when ClaudeCodeModel.Str(block["text"]) is { } words:
                                text.Append(words);
                                break;
                            case "tool_use" when ClaudeCodeModel.Str(block["id"]) is { } id && ClaudeCodeModel.Str(block["name"]) is { } name && !names.ContainsKey(id):
                                names[id] = name;
                                calls.Add(new ToolCall(id, name, secrets.Redact((block["input"] ?? new JsonObject()).ToJsonString())));
                                break;
                        }
                    }

                    if (calls.Count > 0)
                    {
                        Step(conversationId, turnId, text, calls);
                    }

                    break;

                case "user" when ClaudeCodeModel.ContentOf(frame) is { } results:
                    foreach (var block in results.OfType<JsonObject>().Where(block => ClaudeCodeModel.Str(block["type"]) == "tool_result"))
                    {
                        Result(conversationId, turnId, block, names);
                    }

                    break;

                case "result":
                    Finish(conversationId, turnId, frame, text.ToString(), budgetUsd);
                    return;
            }
        }

        // The error output is read on its own, and may still be arriving when the program's output ends.
        using var drained = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await process.WaitForExitAsync(drained.Token).ContinueWith(_ => { }, TaskScheduler.Default);
        string said;
        lock (errors)
        {
            said = secrets.Redact(errors.ToString().Trim());
        }

        throw new ModelException(TurnErrorCodes.ProviderError, "The claude program ended without a result.", said.Length == 0 ? null : said);
    }

    // The words and the calls of one step of the program, which go on once its results are in.
    private void Step(Guid conversationId, Guid turnId, StringBuilder text, List<ToolCall> calls)
    {
        var messageId = Guid.CreateVersion7();
        var said = secrets.Redact(text.ToString());
        if (said.Length > 0)
        {
            conversations.AppendReplyChunk(conversationId, new MessageDeltaData(messageId, turnId, said));
        }

        conversations.CompleteStep(conversationId, new MessageData(messageId, turnId, MessageRoles.Assistant, said), [.. calls], null);
        foreach (var call in calls)
        {
            conversations.StartTool(conversationId, new ToolStartedData(turnId, call.Id, call.Name, call.Arguments));
        }

        text.Clear();
        calls.Clear();
    }

    private void Result(Guid conversationId, Guid turnId, JsonObject block, Dictionary<string, string> names)
    {
        if (ClaudeCodeModel.Str(block["tool_use_id"]) is not { } callId || !names.TryGetValue(callId, out var name))
        {
            return;
        }

        var content = block["content"] switch
        {
            JsonArray parts => string.Join("\n", parts.OfType<JsonObject>().Select(part => ClaudeCodeModel.Str(part["text"])).OfType<string>()),
            var other => ClaudeCodeModel.Str(other) ?? "",
        };
        var failed = block["is_error"] is JsonValue flag && flag.TryGetValue<bool>(out var isError) && isError;
        conversations.CompleteTool(conversationId, new ToolCompletedData(Guid.CreateVersion7(), turnId, callId, name, failed, secrets.Redact(content)));
    }

    private void Finish(Guid conversationId, Guid turnId, JsonObject frame, string pending, double? budgetUsd)
    {
        var subtype = ClaudeCodeModel.Str(frame["subtype"]);
        var reported = ClaudeCodeModel.Str(frame["result"]) is { } result ? secrets.Redact(result) : null;
        var spent = UsageOf(frame);
        var failed = frame["is_error"] is JsonValue flag && flag.TryGetValue<bool>(out var isError) && isError;
        // A job that failed or was stopped has still cost what it cost, and the limits count it.
        if ((failed || subtype is not (null or "success")) && spent is not null)
        {
            usage.Record(conversationId, turnId, UsagePurposes.Reply, ModelName, spent);
        }

        if (subtype == "error_max_budget_usd")
        {
            throw new ModelException(
                TurnErrorCodes.SpendingLimit,
                $"The job has spent the ${(budgetUsd ?? 0).ToString("0.00####", CultureInfo.InvariantCulture)} it was allowed, so it was stopped.");
        }

        if (failed)
        {
            throw ClaudeCodeModel.Failure(ClaudeCodeModel.Status(frame["api_error_status"]), reported);
        }

        if (subtype is not (null or "success"))
        {
            throw new ModelException(TurnErrorCodes.ProviderError, $"The claude program stopped without finishing ({subtype}).", reported);
        }

        var words = reported is { Length: > 0 } ? reported : pending.Length > 0 ? secrets.Redact(pending) : "The job finished without saying anything.";
        var messageId = Guid.CreateVersion7();
        conversations.AppendReplyChunk(conversationId, new MessageDeltaData(messageId, turnId, words));
        conversations.CompleteTurn(conversationId, new MessageData(messageId, turnId, MessageRoles.Assistant, words), spent);
    }

    // What the job cost is the program's own reckoning, at list price, so it counts against the limits and is not shown as a charge.
    private static ModelUsage? UsageOf(JsonObject frame)
    {
        var cost = frame["total_cost_usd"] is JsonValue value && value.TryGetValue<double>(out var total) ? total : (double?)null;
        var counted = ClaudeCodeModel.Usage(frame["usage"], ModelName);
        return counted is null ? cost is null ? null : new ModelUsage(0, 0, null, null, cost) : counted with { ListCostUsd = cost ?? counted.ListCostUsd };
    }

    // The program asks before a call it has not been told to allow. Whatever Enkidu's user says is what it is given.
    private async Task<string> AskAsync(
        Guid conversationId, Guid turnId, string arguments, ConcurrentDictionary<string, string> declined, CancellationToken cancellationToken)
    {
        var asked = ClaudeCodeModel.Parse(arguments) ?? new JsonObject();
        var tool = ClaudeCodeModel.Str(asked["tool_name"]) ?? "unknown";
        var input = asked["input"] ?? new JsonObject();
        var inputText = secrets.Redact(input.ToJsonString());
        // The program asks a second time about a call that was declined, and one decline should cost one wait.
        var key = $"{tool}\n{inputText}";
        var refusal = declined.TryGetValue(key, out var earlier)
            ? earlier
            : await approvals.PermitAsync(
                conversationId,
                turnId,
                TurnScope.Lead,
                new ToolCall(ClaudeCodeModel.Str(asked["tool_use_id"]) ?? Guid.NewGuid().ToString("N"), tool, inputText),
                new ToolIntent(Summary(tool, input), MustAsk: true, AskEvenIfGranted: true),
                cancellationToken);
        if (refusal is not null)
        {
            declined[key] = refusal;
            return new JsonObject { ["behavior"] = "deny", ["message"] = refusal }.ToJsonString();
        }

        return new JsonObject { ["behavior"] = "allow", ["updatedInput"] = input.DeepClone() }.ToJsonString();
    }

    private string Summary(string tool, JsonNode input)
    {
        var text = ClaudeCodeModel.Str(input["command"]) is { } command ? $"{tool}: {command}"
            : ClaudeCodeModel.Str(input["file_path"]) is { } file ? $"{tool}: {file}"
            : $"{tool}: {input.ToJsonString()}";
        // Before it is cut, so that no part of a secret is left at the end.
        text = secrets.Redact(text);
        return text.Length > 2000 ? $"{text[..2000]}... ({text.Length - 2000} more characters)" : text;
    }

    private static void Stop(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // It had ended already, or never started.
        }
    }
}
