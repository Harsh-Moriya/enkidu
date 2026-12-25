using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Enkidu.Contracts;

namespace Enkidu.Core.Models;

/// <summary>
/// Models served by the installed <c>claude</c> program, which is started for each reply: it is given the conversation as
/// a session file to resume, and answers in its stream-json format. The program does the signing in; Enkidu never sees
/// the user's credentials.
/// </summary>
/// <param name="executable">Gives the program's path, as it is now.</param>
/// <param name="stateFolder">Holds the files made for a reply; the program runs in an empty folder inside it.</param>
/// <param name="schemas">Where the tools of a reply are offered, for the program to show the model.</param>
/// <param name="toolsAddress">Gives the address of the MCP endpoint that serves <paramref name="schemas"/>.</param>
/// <param name="silenceLimit">How long to wait for the program's next line before giving a reply up.</param>
public sealed class ClaudeCodeModel(
    Func<string> executable,
    string stateFolder,
    ToolSchemas schemas,
    Func<Uri> toolsAddress,
    TimeSpan? silenceLimit = null) : IChatModel
{
    public const string ProviderName = "claude";

    private const int ProviderMessageLength = 300;

    // Added by the program after a tool result that ends the conversation, or a message that follows one.
    private const string GoOn = "[Go on from what is above.]";

    // The program adds a note of its own folder and shell after the messages, and no setting of its takes it out.
    private const string AboutItsNote = "\n\nA note headed \"# Environment\" may be added to the messages. The working folder and shell it "
        + "names are those of the program that carries your replies, not of your tools. For those, go by these instructions.";

    // Generous, because a model may think for minutes before its first word.
    private readonly TimeSpan _silenceLimit = silenceLimit ?? TimeSpan.FromMinutes(5);

    public async IAsyncEnumerable<ModelOutput> ReplyAsync(
        ModelRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var program = executable();
        var work = Path.Combine(stateFolder, "work");
        OwnerOnlyDirectory.Create(work);
        var promptFile = Path.Combine(stateFolder, $"prompt-{Guid.NewGuid():N}.txt");
        // The prompt may quote the user's notes, so only the owner may read the file.
        await File.WriteAllTextAsync(promptFile, request.SystemPrompt + AboutItsNote, new UTF8Encoding(false), cancellationToken);
        // The tools are offered under a token that only this reply knows, and the program is told where to ask for them.
        using var offered = request.Tools.Count > 0 ? schemas.Offer(request.Tools) : null;
        var toolsFile = offered is null ? null : Path.Combine(stateFolder, $"tools-{Guid.NewGuid():N}.json");
        if (toolsFile is not null)
        {
            await File.WriteAllTextAsync(toolsFile, ToolsConfig(toolsAddress(), offered!.Token), new UTF8Encoding(false), cancellationToken);
        }

        var session = Guid.NewGuid();
        var sessionFile = Path.Combine(stateFolder, $"{session}.jsonl");
        using var process = new Process { StartInfo = StartInfo(program, work, promptFile, sessionFile, request.Model, toolsFile) };
        var errors = new StringBuilder();
        process.ErrorDataReceived += (_, line) =>
        {
            lock (errors)
            {
                if (errors.Length < ProviderMessageLength && line.Data is not null)
                {
                    errors.Append(line.Data).Append(' ');
                }
            }
        };

        var started = false;
        try
        {
            // The conversation, so only the owner may read it, like the prompt.
            await File.WriteAllLinesAsync(
                sessionFile,
                ClaudeSession.Build(request.Messages, withTools: toolsFile is not null, session, request.Model),
                new UTF8Encoding(false),
                cancellationToken);
            Start(process, program);
            started = true;
            process.BeginErrorReadLine();
            // Anything put on the input would be taken for a further message.
            process.StandardInput.Close();
            using var silence = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            string? stopReason = null;
            ModelUsage? usage = null;
            string? failureText = null;
            var calls = new List<ToolCall>();
            var ended = false;
            while (!ended && await NextLineAsync(process.StandardOutput, silence, cancellationToken) is { } line)
            {
                if (Parse(line) is not { } frame)
                {
                    continue;
                }

                switch (Str(frame["type"]))
                {
                    case "stream_event" when frame["event"] is JsonObject streamed:
                        switch (Str(streamed["type"]))
                        {
                            case "content_block_delta" when Str(streamed["delta"]?["type"]) == "text_delta"
                                && Str(streamed["delta"]?["text"]) is { Length: > 0 } text:
                                yield return new ReplyText(text);
                                break;
                            case "message_delta":
                                stopReason = Str(streamed["delta"]?["stop_reason"]) ?? stopReason;
                                usage = Usage(streamed["usage"], request.Model) ?? usage;
                                break;
                            case "message_stop":
                                ended = true;
                                break;
                        }

                        break;

                    // A program that cannot reach the tools endpoint goes on without them, and the model would answer as if it had none.
                    case "system" when request.Tools.Count > 0 && ToolsUnreachable(frame):
                        throw new ModelException(
                            TurnErrorCodes.ProviderError,
                            "The claude program could not reach Enkidu's tools endpoint, so the model was not given the tools.",
                            new Uri(toolsAddress(), ToolSchemas.EndpointPath).AbsoluteUri);

                    // The words of a failure come as an assistant message from no model, ahead of the result that says it failed.
                    case "assistant" when Str(frame["message"]?["model"]) == "<synthetic>":
                        failureText = frame["message"]?["content"] is JsonArray { Count: > 0 } content ? Str(content[0]?["text"]) ?? failureText : failureText;
                        break;

                    case "assistant" when ContentOf(frame) is { } blocks:
                        foreach (var block in blocks.OfType<JsonObject>().Where(block => Str(block["type"]) == "tool_use"))
                        {
                            if (Str(block["id"]) is { } id && Str(block["name"]) is { } name && calls.TrueForAll(call => call.Id != id))
                            {
                                calls.Add(new ToolCall(id, name.StartsWith(ClaudeSession.ToolPrefix, StringComparison.Ordinal) ? name[ClaudeSession.ToolPrefix.Length..] : name, (block["input"] ?? new JsonObject()).ToJsonString()));
                            }
                        }

                        break;

                    case "result" when frame["is_error"] is JsonValue { } flag && flag.TryGetValue<bool>(out var isError) && isError:
                        throw Failure(Status(frame["api_error_status"]), failureText ?? Str(frame["result"]));
                }
            }

            if (!ended)
            {
                if (failureText is null)
                {
                    // The error output is read on its own, and may still be arriving when the reply output ends.
                    using var drained = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await process.WaitForExitAsync(drained.Token).ContinueWith(_ => { }, TaskScheduler.Default);
                }

                throw failureText is null
                    ? new ModelException(TurnErrorCodes.ProviderError, "The claude program ended without a reply.", Tail(errors))
                    : Failure(null, failureText);
            }

            foreach (var call in calls)
            {
                yield return new ReplyToolCall(call);
            }

            yield return new ReplyEnd(calls.Count > 0 ? "tool_calls" : FinishReason(stopReason), usage);
        }
        finally
        {
            // The program stays alive for a while after the reply, and a cancelled turn must not leave it running.
            if (started)
            {
                Stop(process);
                await Task.Run(() => process.WaitForExit(TimeSpan.FromSeconds(5)), CancellationToken.None);
            }

            File.Delete(promptFile);
            File.Delete(sessionFile);
            if (toolsFile is not null)
            {
                File.Delete(toolsFile);
            }
        }
    }

    internal static bool ToolsUnreachable(JsonObject frame) =>
        Str(frame["subtype"]) == "init"
        && frame["mcp_servers"] is JsonArray servers
        && servers.OfType<JsonObject>().Any(server => Str(server["name"]) == "enkidu" && Str(server["status"]) is "failed" or "needs-auth");

    internal static ModelException Failure(int? status, string? text)
    {
        var signedOut = status == 401 || text?.Contains("/login", StringComparison.Ordinal) == true;
        var (code, message) = status switch
        {
            _ when signedOut => (TurnErrorCodes.ProviderAuth, "Claude is not signed in, or the sign-in has ended. Run claude in a terminal and sign in again."),
            402 => (TurnErrorCodes.InsufficientCredit, "The Claude account is out of credit."),
            429 => (TurnErrorCodes.RateLimited, "Claude is limiting use of the account. Try again later."),
            null or 408 or >= 500 or < 400 => (TurnErrorCodes.ProviderError, status is { } failed ? $"Claude failed ({failed})." : "Claude failed."),
            _ => (TurnErrorCodes.RequestRejected, $"Claude rejected the request ({status})."),
        };
        return new ModelException(code, message, Truncate(text));
    }

    internal static string ToolsConfig(Uri address, string token) => new JsonObject
    {
        ["mcpServers"] = new JsonObject
        {
            ["enkidu"] = new JsonObject
            {
                ["type"] = "http",
                ["url"] = new Uri(address, ToolSchemas.EndpointPath).AbsoluteUri,
                ["headers"] = new JsonObject { ["Authorization"] = $"Bearer {token}" },
            },
        },
    }.ToJsonString();

    private static ProcessStartInfo StartInfo(string program, string work, string promptFile, string sessionFile, string model, string? toolsFile)
    {
        var info = new ProcessStartInfo(program)
        {
            WorkingDirectory = work,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        // Nothing of the user's own setup (settings, memory, skills, tools) may reach the model, as Enkidu gives its own.
        foreach (var argument in new[]
        {
            "-p", "--model", model, "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
            "--include-partial-messages", "--tools", "", "--system-prompt-file", promptFile, "--setting-sources", "",
            "--strict-mcp-config", "--disable-slash-commands", "--max-turns", "1", "--permission-mode", "dontAsk",
            "--no-session-persistence", "--resume", sessionFile,
        })
        {
            info.ArgumentList.Add(argument);
        }

        if (toolsFile is not null)
        {
            info.ArgumentList.Add("--mcp-config");
            info.ArgumentList.Add(toolsFile);
        }

        ScrubEnvironment(info.Environment);
        // Enkidu compacts and retries by itself.
        info.Environment["DISABLE_AUTO_COMPACT"] = "1";
        info.Environment["CLAUDE_CODE_MAX_RETRIES"] = "0";
        // Answer the resumed session as it stands, with nothing put on the input.
        info.Environment["CLAUDE_CODE_RESUME_INTERRUPTED_TURN"] = "1";
        info.Environment["CLAUDE_CODE_RESUME_PROMPT"] = GoOn;
        return info;
    }

    private static readonly string[] KeptSettings =
    [
        "CLAUDE_CODE_USE_", "CLAUDE_CODE_SKIP_", "CLAUDE_CODE_OAUTH_TOKEN", "CLAUDE_CODE_GIT_BASH_PATH", "CLAUDE_CONFIG_DIR",
    ];

    /// <summary>
    /// Takes out the variables a running Claude Code leaves for its own children: they would make this program a child of
    /// that session, and carry its tokens and folders. What picks the account or the cloud provider stays.
    /// </summary>
    internal static void ScrubEnvironment(IDictionary<string, string?> environment)
    {
        foreach (var name in environment.Keys.Where(name =>
            name.StartsWith("CLAUDE", StringComparison.OrdinalIgnoreCase)
            && !KeptSettings.Any(kept => name.StartsWith(kept, StringComparison.OrdinalIgnoreCase))).ToList())
        {
            environment.Remove(name);
        }
    }

    private static void Start(Process process, string program)
    {
        try
        {
            process.Start();
        }
        catch (Exception exception) when (exception is Win32Exception or IOException)
        {
            throw new ModelException(
                TurnErrorCodes.ProviderNotInstalled, $"The claude program at {program} could not be started.", innerException: exception);
        }
    }

    private async Task<string?> NextLineAsync(StreamReader output, CancellationTokenSource silence, CancellationToken cancellationToken)
    {
        silence.CancelAfter(_silenceLimit);
        try
        {
            return await output.ReadLineAsync(silence.Token);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ModelException(
                TurnErrorCodes.ProviderTimeout, "Claude has been silent for too long, so the reply was given up.", innerException: exception);
        }
    }

    internal static JsonObject? Parse(string line)
    {
        try
        {
            return JsonNode.Parse(line) as JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    internal static ModelUsage? Usage(JsonNode? usage, string model)
    {
        if (usage is not JsonObject counted)
        {
            return null;
        }

        var input = Count(counted, "input_tokens") + Count(counted, "cache_creation_input_tokens") + Count(counted, "cache_read_input_tokens");
        var output = Count(counted, "output_tokens");
        long? cached = counted["cache_read_input_tokens"] is null ? null : Count(counted, "cache_read_input_tokens");
        return new ModelUsage(input, output, null, cached, ClaudeListPrices.Estimate(model, input, output, cached));
    }

    private static long Count(JsonObject counted, string name) => counted[name] is JsonValue value && value.TryGetValue<long>(out var number) ? number : 0;

    internal static JsonArray? ContentOf(JsonObject frame) => frame["message"]?["content"] as JsonArray;

    internal static string? Str(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    internal static int? Status(JsonNode? status) => status is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

    private static string FinishReason(string? stopReason) => stopReason switch
    {
        null or "end_turn" or "stop_sequence" => "stop",
        "max_tokens" => "length",
        _ => stopReason,
    };

    private static string? Tail(StringBuilder errors)
    {
        lock (errors)
        {
            return Truncate(errors.ToString().Trim());
        }
    }

    private static string? Truncate(string? text) => text?.Length > ProviderMessageLength ? text[..ProviderMessageLength] + "..." : text;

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
