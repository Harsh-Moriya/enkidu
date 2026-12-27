using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Playwright;

namespace Enkidu.EndToEnd.Tests;

/// <summary>Runs script inside a page's service worker, which Playwright gives no handle on.</summary>
internal sealed class WorkerSession : IDisposable
{
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _asked = new();
    private readonly ICDPSession _browser;
    private readonly string _session;
    private int _id;

    private WorkerSession(ICDPSession browser, string session)
    {
        _browser = browser;
        _session = session;
        browser.Event("Target.receivedMessageFromTarget").OnEvent += (_, received) =>
        {
            var message = JsonDocument.Parse(received!.Value.GetProperty("message").GetString()!).RootElement;
            if (message.TryGetProperty("id", out var id) && _asked.TryRemove(id.GetInt32(), out var answer))
            {
                answer.SetResult(message.GetProperty("result"));
            }
        };
    }

    public static async Task<WorkerSession> AttachAsync(IBrowser browser, string script)
    {
        var devtools = await browser.NewBrowserCDPSessionAsync();
        var targets = (await devtools.SendAsync("Target.getTargets"))!.Value.GetProperty("targetInfos");
        var worker = targets.EnumerateArray().Single(target => target.GetProperty("url").GetString() == script);
        var attached = await devtools.SendAsync("Target.attachToTarget", new Dictionary<string, object>
        {
            ["targetId"] = worker.GetProperty("targetId").GetString()!,
        });
        return new WorkerSession(devtools, attached!.Value.GetProperty("sessionId").GetString()!);
    }

    /// <summary>What the script comes to, as text.</summary>
    public async Task<string?> EvaluateAsync(string script)
    {
        var id = Interlocked.Increment(ref _id);
        var answer = _asked.GetOrAdd(id, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
        await _browser.SendAsync("Target.sendMessageToTarget", new Dictionary<string, object>
        {
            ["sessionId"] = _session,
            ["message"] = JsonSerializer.Serialize(new
            {
                id,
                method = "Runtime.evaluate",
                @params = new { expression = script, awaitPromise = true, returnByValue = true },
            }),
        });
        var result = await answer.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
        Assert.False(result.TryGetProperty("exceptionDetails", out var thrown), thrown.ToString());
        return result.GetProperty("result").TryGetProperty("value", out var value) ? value.ToString() : null;
    }

    public void Dispose() => _ = _browser.DetachAsync();
}
