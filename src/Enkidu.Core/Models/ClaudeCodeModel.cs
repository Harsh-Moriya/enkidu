using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Enkidu.Contracts;

namespace Enkidu.Core.Models;

/// <summary>
/// Models served by the installed <c>claude</c> program, which is started for each reply and talked to in its stream-json
/// format. The program does the signing in; Enkidu never sees the user's credentials.
/// </summary>
/// <param name="executable">Gives the program's path, as it is now.</param>
/// <param name="stateFolder">Holds the files made for a reply; the program runs in an empty folder inside it.</param>
/// <param name="silenceLimit">How long to wait for the program's next line before giving a reply up.</param>
public sealed class ClaudeCodeModel(Func<string> executable, string stateFolder, TimeSpan? silenceLimit = null) : IChatModel
{
    public const string ProviderName = "claude";

    private const int ProviderMessageLength = 300;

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
        await File.WriteAllTextAsync(promptFile, SystemPrompt(request), new UTF8Encoding(false), cancellationToken);
        using var process = new Process { StartInfo = StartInfo(program, work, promptFile, request.Model) };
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
            Start(process, program);
            started = true;
            process.BeginErrorReadLine();
            var writing = WriteFramesAsync(process, ClaudeFrames.Build(request.Messages));
            using var silence = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            string? stopReason = null;
            ModelUsage? usage = null;
            string? failureText = null;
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
                                usage = Usage(streamed["usage"]) ?? usage;
                                break;
                            case "message_stop":
                                ended = true;
                                break;
                        }

                        break;

                    // The words of a failure come as an assistant message from no model, ahead of the result that says it failed.
                    case "assistant" when Str(frame["message"]?["model"]) == "<synthetic>":
                        failureText = frame["message"]?["content"] is JsonArray { Count: > 0 } content ? Str(content[0]?["text"]) ?? failureText : failureText;
                        break;

                    case "result" when frame["is_error"] is JsonValue { } flag && flag.TryGetValue<bool>(out var isError) && isError:
                        throw Failure(Status(frame["api_error_status"]), failureText ?? Str(frame["result"]));
                }
            }

            if (!ended)
            {
                throw failureText is null
                    ? new ModelException(TurnErrorCodes.ProviderError, "The claude program ended without a reply.", Tail(errors))
                    : Failure(null, failureText);
            }

            await writing;
            yield return new ReplyEnd(FinishReason(stopReason), usage);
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
        }
    }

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

    private static string SystemPrompt(ModelRequest request) => request.Tools.Count == 0
        ? request.SystemPrompt ?? ""
        : $"{request.SystemPrompt}\n\nNo tools are available in this chat, whatever is said above: answer from the conversation alone.";

    private static ProcessStartInfo StartInfo(string program, string work, string promptFile, string model)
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
            "--no-session-persistence",
        })
        {
            info.ArgumentList.Add(argument);
        }

        ScrubEnvironment(info.Environment);
        // Enkidu compacts and retries by itself.
        info.Environment["DISABLE_AUTO_COMPACT"] = "1";
        info.Environment["CLAUDE_CODE_MAX_RETRIES"] = "0";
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

    private static async Task WriteFramesAsync(Process process, IReadOnlyList<string> frames)
    {
        try
        {
            foreach (var frame in frames)
            {
                await process.StandardInput.WriteLineAsync(frame);
            }

            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The program ended first, and what it said then is what is reported.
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

    private static JsonObject? Parse(string line)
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

    private static ModelUsage? Usage(JsonNode? usage) => usage is JsonObject counted
        ? new ModelUsage(Count(counted, "input_tokens") + Count(counted, "cache_creation_input_tokens") + Count(counted, "cache_read_input_tokens"), Count(counted, "output_tokens"), null)
        : null;

    private static long Count(JsonObject counted, string name) => counted[name] is JsonValue value && value.TryGetValue<long>(out var number) ? number : 0;

    private static string? Str(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static int? Status(JsonNode? status) => status is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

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
