using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Enkidu.Core;
using Enkidu.Core.Models;
using Enkidu.Core.Tests;
using Microsoft.Playwright;

namespace Enkidu.EndToEnd.Tests;

/// <summary>
/// The web app as a person uses it: the published program, a real browser and a passkey in the browser's own virtual
/// authenticator. It needs the app built (<c>npm ci &amp;&amp; npm run build</c> in <c>src/Enkidu.Web</c>) and Chrome or Edge.
/// </summary>
public sealed class WebAppTests : IDisposable
{
    private readonly TemporaryHome _home = new();

    // Set once a test has a program to run, and so perhaps a service to stop.
    private string? _program;

    private StubOpenRouter? _model;

    private string? _telegram;
    private string? _google;

    private string? _microsoft;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (_program is not null)
        {
            RunAsync("stop").GetAwaiter().GetResult();
        }

        _home.Dispose();
    }

    [Fact]
    public async Task A_chat_is_held_and_what_it_asks_is_answered_from_the_app()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        // What a model could write to run script here, or to have the browser fetch from elsewhere.
        using var model = new StubOpenRouter(
            TestPorts.Next(),
            "All **done**. <img src=x onerror=alert(1)> ![chart](http://example.invalid/chart.png)\n\n```bash\ndf -h\n```",
            said => said.Contains("restart", StringComparison.Ordinal) ? ("shell", """{"command":"echo restarted"}""")
                : said.Contains("ask me", StringComparison.Ordinal) ? ("ask_user", """{"question":"Which project?"}""")
                : said.Contains("plan a trip", StringComparison.Ordinal)
                    ? ("ask_user", """{"question":"What should it include?","several":true,"options":[{"label":"The palace"},{"label":"A boat","detail":"an hour on the lake"}]}""")
                : null);
        var (_, page, refused, _) = await PairAsync(browser, model);
        var fetched = new List<string>();
        page.Request += (_, request) => fetched.Add(request.Url);
        var message = page.GetByLabel("Message");
        var approval = page.GetByRole(AriaRole.Region, new() { Name = "Approval" });
        var replies = page.Locator(".it");

        var places = page.GetByRole(AriaRole.Navigation, new() { Name = "Places" });
        Task Open(string place) => places.GetByRole(AriaRole.Link, new() { Name = place }).ClickAsync();
        ILocator Heading(string name) => page.GetByRole(AriaRole.Heading, new() { Name = name });
        ILocator Part(string name) => page.GetByRole(AriaRole.Region, new() { Name = name });

        // As long as a chat's first words can be, which then name it beside the question.
        const string Asked = "Please restart it, and remind me of a few things tomorrow at 6 45 pm, with the list kept as I wrote it";
        const string Ran = "Ran a command";
        await Open("Chats");
        await page.GetByRole(AriaRole.Button, new() { Name = "New chat" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Start chat" }).ClickAsync();
        await message.FillAsync(Asked);
        await page.GetByRole(AriaRole.Button, new() { Name = "Send" }).ClickAsync();
        await Assertions.Expect(approval).ToContainTextAsync("echo restarted");
        await Assertions.Expect(page.Locator(".me")).ToHaveTextAsync(Asked);

        // A phone's other chats say that something waits, and the one that asks does not say it twice.
        var waits = page.GetByRole(AriaRole.Link, new() { Name = "1 thing waits for you" });
        await Assertions.Expect(waits).ToHaveCountAsync(0);
        var asking = page.Url;
        await page.GotoAsync(new Uri(new Uri(asking), "/#/new").ToString());
        await Assertions.Expect(waits).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Back" }).ClickAsync();
        await Assertions.Expect(approval).ToContainTextAsync("echo restarted");

        // The same question waits on Today, and is answered there.
        await page.GetByRole(AriaRole.Button, new() { Name = "Back" }).ClickAsync();
        await Open("Today");
        await Assertions.Expect(Heading("1 thing for you")).ToBeVisibleAsync();
        await Assertions.Expect(Part("Running now")).ToContainTextAsync("waiting for you");
        var lines = await approval.Locator(".label span").First.EvaluateAsync<double>(
            "word => word.getBoundingClientRect().height / parseFloat(getComputedStyle(word).lineHeight)");
        Assert.True(lines < 1.5, $"What is asked for is broken over {lines} lines.");
        await approval.GetByRole(AriaRole.Button, new() { Name = "Yes", Exact = true }).ClickAsync();
        await Assertions.Expect(approval).ToHaveCountAsync(0);
        await Assertions.Expect(Heading("All clear")).ToBeVisibleAsync();
        await Open("Chats");
        await page.GetByRole(AriaRole.Navigation, new() { Name = "Chats" }).GetByRole(AriaRole.Link).ClickAsync();
        await Assertions.Expect(page.Locator(".tool")).ToHaveTextAsync([Ran]);
        await Assertions.Expect(replies).ToContainTextAsync(["All done."]);

        // And one answered in the chat itself, which was open all along.
        await message.FillAsync("restart it once more");
        await message.PressAsync("Enter");
        await approval.GetByRole(AriaRole.Button, new() { Name = "Yes", Exact = true }).ClickAsync();
        await Assertions.Expect(replies).ToHaveCountAsync(2);
        await Assertions.Expect(page.Locator(".tool")).ToHaveTextAsync([Ran, Ran]);
        Assert.Equal(0, await page.Locator(".scroll").EvaluateAsync<int>("box => box.scrollWidth - box.clientWidth"));

        // A question is answered by picking and by writing, and the message box answers the next. Each then stands in one line.
        var asked = page.GetByRole(AriaRole.Region, new() { Name = "Question" });
        await message.FillAsync("plan a trip");
        await message.PressAsync("Enter");
        await asked.GetByRole(AriaRole.Checkbox, new() { Name = "A boat" }).ClickAsync();
        await asked.GetByRole(AriaRole.Checkbox, new() { Name = "The palace" }).ClickAsync();
        await asked.GetByRole(AriaRole.Checkbox, new() { Name = "Something else" }).ClickAsync();
        await asked.GetByLabel("Your answer").FillAsync("a good cafe");
        await asked.GetByRole(AriaRole.Button, new() { Name = "Answer" }).ClickAsync();
        await Assertions.Expect(asked).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".answered")).ToHaveTextAsync(["What should it include? The palace, A boat, a good cafe"]);
        await Assertions.Expect(replies).ToHaveCountAsync(3);
        await message.FillAsync("plan a trip once more");
        await message.PressAsync("Enter");
        await Assertions.Expect(asked).ToBeVisibleAsync();
        await message.FillAsync("Nothing");
        await message.PressAsync("Enter");
        await Assertions.Expect(page.Locator(".answered").Nth(1)).ToHaveTextAsync("What should it include? Nothing");
        await Assertions.Expect(replies).ToHaveCountAsync(4);
        await Assertions.Expect(page.Locator(".me").GetByText("Nothing")).ToHaveCountAsync(0);

        // A tool's line opens what it ran and what came back, and a reply is copied as it was written.
        var detail = page.GetByRole(AriaRole.Dialog);
        await page.Locator(".tool").First.ClickAsync();
        await Assertions.Expect(detail.Locator("pre")).ToHaveCountAsync(2);
        await Assertions.Expect(detail.Locator("pre").First).ToHaveTextAsync("echo restarted");
        await Assertions.Expect(detail.Locator("pre").Last).ToContainTextAsync("restarted");
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(detail).ToHaveCountAsync(0);
        await page.Context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"]);
        var held = page.GetByRole(AriaRole.Dialog, new() { Name = "Message" });
        Task HoldAsync(ILocator on) => on.ClickAsync(new() { Button = MouseButton.Right, Position = new() { X = 12, Y = 12 } });
        ILocator Choice(string name) => held.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        Task<string> CopiedAsync() => page.EvaluateAsync<string>("() => navigator.clipboard.readText()");
        // A block of code is copied by itself.
        await Assertions.Expect(replies.First.Locator(".snippet")).ToContainTextAsync("bash");
        await replies.First.GetByRole(AriaRole.Button, new() { Name = "Copy" }).ClickAsync();
        await Assertions.Expect(replies.First.GetByRole(AriaRole.Button)).ToHaveTextAsync("Copied");
        Assert.Equal("df -h", await CopiedAsync());
        // The menu redraws the chat, and the block of code is still the one it was, with what it says.
        var block = replies.First.Locator(".snippet button");
        await block.EvaluateAsync("button => button.dataset.seen = 'yes'");
        await HoldAsync(replies.First);
        await Assertions.Expect(block).ToHaveAttributeAsync("data-seen", "yes");
        // No choice is marked as taken before one is.
        await Assertions.Expect(held).ToBeFocusedAsync();
        await Choice("Copy").ClickAsync();
        await Assertions.Expect(held).ToHaveCountAsync(0);
        Assert.Contains("All **done**.", await CopiedAsync(), StringComparison.Ordinal);
        await HoldAsync(page.Locator(".me").First);
        await Choice("Copy").ClickAsync();
        Assert.Equal(Asked, await CopiedAsync());

        // A part of a message is picked where it is shown again, with the browser's own menu to copy it.
        await HoldAsync(replies.First);
        await Choice("Select text").ClickAsync();
        var picking = page.GetByRole(AriaRole.Dialog, new() { Name = "Select text" });
        await Assertions.Expect(picking).ToContainTextAsync("All done.");
        // A menu of the browser's comes only where the event is let be.
        static Task<bool> OwnMenuAsync(ILocator of) =>
            of.EvaluateAsync<bool>("box => box.dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true }))");
        Assert.True(await OwnMenuAsync(picking.Locator(".selectable")));
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(picking).ToHaveCountAsync(0);
        Assert.True(await OwnMenuAsync(message));
        Assert.False(await OwnMenuAsync(page.Locator("header.bar")));

        // The model's HTML is not taken and its picture is not fetched.
        await Assertions.Expect(page.Locator(".it img")).ToHaveCountAsync(0);
        await Assertions.Expect(replies.First.GetByRole(AriaRole.Link, new() { Name = "Picture: chart" })).ToBeVisibleAsync();
        Assert.DoesNotContain(fetched, url => url.Contains("example.invalid", StringComparison.Ordinal));

        // Opened afresh, what is stored reads the same.
        var chat = page.Url;
        await page.ReloadAsync();
        await Assertions.Expect(page.Locator(".tool")).ToHaveTextAsync([Ran, Ran]);
        await Assertions.Expect(page.Locator(".me")).ToHaveCountAsync(4);
        await Assertions.Expect(replies).ToHaveCountAsync(4);

        // Out of sight, the app stops following the chat, so that the service sends its questions elsewhere.
        var left = new TaskCompletionSource();
        page.RequestFailed += (_, request) =>
        {
            if (request.Url.Contains("/events", StringComparison.Ordinal))
            {
                left.TrySetResult();
            }
        };
        await page.EvaluateAsync(
            "() => { Object.defineProperty(document, 'visibilityState', { value: 'hidden', configurable: true }); document.dispatchEvent(new Event('visibilitychange')); }");
        await left.Task.WaitAsync(TimeSpan.FromSeconds(10), Cancellation);
        await page.EvaluateAsync(
            "() => { Object.defineProperty(document, 'visibilityState', { value: 'visible', configurable: true }); document.dispatchEvent(new Event('visibilitychange')); }");

        // A question a task asks reaches Today by itself.
        await page.GetByRole(AriaRole.Button, new() { Name = "Back" }).ClickAsync();
        await Open("Today");
        await RunAsync("tasks", "add", "which", "--title", "Which project", "--prompt", "ask me which project", "--release");
        var question = page.GetByRole(AriaRole.Region, new() { Name = "Question" });
        await Assertions.Expect(question).ToContainTextAsync("Which project?");
        await question.GetByLabel("Your answer").FillAsync("The garden one");
        await question.GetByRole(AriaRole.Button, new() { Name = "Answer" }).ClickAsync();
        await Assertions.Expect(question).ToHaveCountAsync(0);
        await Assertions.Expect(Part("Finished today")).ToContainTextAsync("which");

        // Tasks are listed by where they stand, and what is released says when it comes next.
        await RunAsync("tasks", "add", "nightly", "--title", "Nightly", "--prompt", "tidy up", "--cron", "0 2 * * *");
        await Open("Tasks");
        await Assertions.Expect(Part("Held")).ToContainTextAsync("not released · every day");
        await Assertions.Expect(Part("Done")).ToContainTextAsync("which");
        await RunAsync("tasks", "release", "nightly");
        await Open("Today");
        await Assertions.Expect(Part("Next up")).ToContainTextAsync(new Regex("nightly(today|tonight|tomorrow) "));
        Assert.Equal(0, await page.Locator("main").EvaluateAsync<int>("main => main.scrollWidth - main.clientWidth"));
        await Open("Tasks");
        await Assertions.Expect(Part("Released")).ToContainTextAsync("nightly");

        // At a computer's width the list stays beside the chat.
        await page.SetViewportSizeAsync(1280, 800);
        await page.GotoAsync(chat);
        await Assertions.Expect(page.GetByRole(AriaRole.Searchbox)).ToBeVisibleAsync();
        await Assertions.Expect(replies).ToHaveCountAsync(4);
        await Assertions.Expect(page.GetByRole(AriaRole.Navigation, new() { Name = "Chats" }).Locator("[aria-current=page]")).ToHaveCountAsync(1);
        await page.Keyboard.PressAsync("Control+k");
        await Assertions.Expect(page.GetByRole(AriaRole.Searchbox)).ToBeFocusedAsync();

        // And Today has its three columns side by side.
        await Open("Today");
        await Assertions.Expect(Heading("Needs you")).ToBeVisibleAsync();
        var needs = (await Part("Needs you").BoundingBoxAsync())!;
        var done = (await Part("Finished today").BoundingBoxAsync())!;
        Assert.True(done.X > needs.X + needs.Width, "The columns are not side by side.");

        Assert.Contains(model.Requests, request => request.Body.Contains("The garden one", StringComparison.Ordinal));
        Assert.Empty(refused);
    }

    [Fact]
    public async Task A_device_is_added_with_a_code_signs_in_again_and_is_signed_out_when_removed()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        var (on, page, refused, webPort) = await PairAsync(browser);
        var signedIn = page.GetByRole(AriaRole.Heading, new() { Name = "This phone" });
        await page.GetByRole(AriaRole.Link, new() { Name = "More" }).ClickAsync();
        // The release's number, without the commit it was built from.
        await Assertions.Expect(page.Locator("header")).ToContainTextAsync(new Regex(@"Enkidu \d+\.\d+\.\d+ · running"));
        await page.GetByRole(AriaRole.Link, new() { Name = "This phone" }).ClickAsync();
        await Assertions.Expect(signedIn).ToBeVisibleAsync();
        // Nothing is wider than the phone, which would let the screen be dragged sideways.
        Assert.Equal(0, await page.Locator(".pane .scroll").EvaluateAsync<int>("box => box.scrollWidth - box.clientWidth"));
        await page.ReloadAsync();
        await Assertions.Expect(signedIn).ToBeVisibleAsync();

        await page.GetByRole(AriaRole.Button, new() { Name = "Dark" }).ClickAsync();
        await page.ReloadAsync();
        await Assertions.Expect(page.Locator("html")).ToHaveAttributeAsync("data-theme", "dark");
        await Assertions.Expect(page.Locator("meta[name=theme-color]")).ToHaveAttributeAsync("content", "#0c0d0c");

        await page.GetByRole(AriaRole.Button, new() { Name = "Sign out" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in with passkey" }).ClickAsync();
        await Assertions.Expect(signedIn).ToBeVisibleAsync();

        // Another device is added, seen here and removed here, which signs it out where it is.
        var devices = page.GetByRole(AriaRole.List, new() { Name = "Signed-in devices" }).GetByRole(AriaRole.Listitem);
        await Assertions.Expect(devices).ToContainTextAsync(["this device"]);
        await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Remove" })).ToHaveCountAsync(0);
        var tablet = await OpenAsync(browser, webPort, "Tablet", refused);
        await page.GetByRole(AriaRole.Button, new() { Name = "Back" }).ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "This phone" }).ClickAsync();
        await Assertions.Expect(devices).ToHaveCountAsync(2);
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Confirm" }).ClickAsync();
        await Assertions.Expect(devices).ToHaveCountAsync(1);
        await Assertions.Expect(tablet.GetByRole(AriaRole.Button, new() { Name = "Sign in with passkey" }))
            .ToBeVisibleAsync(new() { Timeout = 15_000 });

        await RunAsync("web", "remove", "My phone");
        await page.ReloadAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in with passkey" }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Alert)).ToHaveTextAsync("The passkey was not accepted.");

        Assert.Contains($"http://localhost:{webPort}", on);
        Assert.Empty(refused);
    }

    // A browser with no screen has no push service, so it is given a subscription as one would make it.
    private const string StandInSubscription = """
        let current = null;
        PushManager.prototype.subscribe = async ({ applicationServerKey }) => {
          const key = atob(applicationServerKey.replaceAll('-', '+').replaceAll('_', '/'));
          current = {
            options: { applicationServerKey: Uint8Array.from(key, letter => letter.charCodeAt(0)).buffer },
            toJSON: () => ({ endpoint: 'https://push.invalid/phone', keys: { p256dh: 'B' + 'A'.repeat(86), auth: 'A'.repeat(22) } }),
            unsubscribe: async () => ((current = null), true),
          };
          return current;
        };
        PushManager.prototype.getSubscription = async () => current;
        """;

    [Fact]
    public async Task Notifications_are_turned_on_and_an_approval_is_answered_from_one()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        using var model = new StubOpenRouter(
            TestPorts.Next(), "Restarted it.", said => said.Contains("restart", StringComparison.Ordinal) ? ("shell", """{"command":"echo restarted"}""") : null);
        var (_, page, refused, webPort) = await PairAsync(browser, model);
        var origin = $"http://localhost:{webPort}";
        await page.Context.GrantPermissionsAsync(["notifications"], new() { Origin = origin });
        await page.AddInitScriptAsync(StandInSubscription);
        await page.ReloadAsync();
        var offer = page.GetByRole(AriaRole.Button, new() { Name = "Turn on notifications" });
        var onThisPhone = page.GetByRole(AriaRole.Switch, new() { Name = "On this phone" });
        var details = page.GetByRole(AriaRole.Switch, new() { Name = "Show what is asked" });

        await offer.ClickAsync();
        await Assertions.Expect(offer).ToHaveCountAsync(0);
        await page.GetByRole(AriaRole.Link, new() { Name = "More" }).ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "This phone" }).ClickAsync();
        await Assertions.Expect(onThisPhone).ToBeCheckedAsync();
        await details.ClickAsync();
        await Assertions.Expect(details).Not.ToBeCheckedAsync();
        Assert.Equal(0, await page.Locator(".pane .scroll").EvaluateAsync<int>("box => box.scrollWidth - box.clientWidth"));

        await page.GetByRole(AriaRole.Button, new() { Name = "Back" }).ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Chats" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "New chat" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Start chat" }).ClickAsync();
        await page.GetByLabel("Message").FillAsync("Please restart it");
        await page.GetByRole(AriaRole.Button, new() { Name = "Send" }).ClickAsync();
        var approval = page.GetByRole(AriaRole.Region, new() { Name = "Approval" });
        await Assertions.Expect(approval).ToContainTextAsync("echo restarted");
        var chat = page.Url;
        var waiting = await page.EvaluateAsync<string[]>(
            "async () => { const [call] = (await (await fetch('/v1/approvals?pending')).json()).items; return [call.conversationId, call.approvalId]; }");

        // The app is shut, and the browser is pushed a message, which its worker shows.
        using var worker = await PushAsync(browser, page, origin, $$"""
            {"title":"Approve · a chat","body":"echo restarted","tag":"one","conversationId":"{{waiting[0]}}","approvalId":"{{waiting[1]}}"}
            """);
        var shown = await worker.EvaluateAsync("""
            (async () => {
              let found;
              while (!(found = await self.registration.getNotifications()).length) await new Promise(done => setTimeout(done, 50));
              return found.map(n => [n.title, n.body, ...n.actions.map(a => a.title)].join('|')).join();
            })()
            """);
        Assert.Equal("Approve · a chat|echo restarted|Yes|No", shown);

        // Pressing Yes there is taken by the service, which the reply in the chat shows.
        await worker.EvaluateAsync("""
            (async () => {
              const [notification] = await self.registration.getNotifications();
              self.dispatchEvent(new NotificationEvent('notificationclick', { notification, action: 'yes' }));
            })()
            """);
        // Opening the app gives the service the subscription again. Turned off while that is under way, it stays off.
        await page.RouteAsync("**/v1/web/push", async route =>
        {
            if (route.Request.Method == "PUT")
            {
                await Task.Delay(TimeSpan.FromSeconds(2), Cancellation);
            }

            await route.ContinueAsync();
        });
        var givenAgain = page.WaitForResponseAsync(response => response.Request.Method == "PUT" && response.Url.EndsWith("/v1/web/push", StringComparison.Ordinal));
        await page.GotoAsync(chat);
        await Assertions.Expect(page.Locator(".it")).ToContainTextAsync(["Restarted it."]);
        await Assertions.Expect(approval).ToHaveCountAsync(0);

        await page.GotoAsync($"{origin}/#/phone");
        await onThisPhone.ClickAsync();
        await Assertions.Expect(onThisPhone).Not.ToBeCheckedAsync();
        await Assertions.Expect(details).ToHaveCountAsync(0);
        await givenAgain;
        await page.ReloadAsync();
        await Assertions.Expect(onThisPhone).Not.ToBeCheckedAsync();
        Assert.Empty(refused);
    }

    [Fact]
    public async Task A_file_goes_from_the_app_to_the_agent_and_one_comes_back_to_be_saved()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        using var model = new StubOpenRouter(
            TestPorts.Next(),
            "Done.",
            said => said.Contains("send me", StringComparison.Ordinal) ? ("send_file", """{"path":"report.txt","caption":"This week's"}""")
                : said.Contains("write it", StringComparison.Ordinal) ? ("write_file", """{"path":"summary.md","content":"# Summary"}""")
                : null,
            sees: true);
        var (_, page, refused, _) = await PairAsync(browser, model);
        var folder = Directory.CreateDirectory(Path.Combine(_home.Paths.FilesDirectory, "chat")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "report.txt"), "the report", Cancellation);
        await page.GetByRole(AriaRole.Link, new() { Name = "Chats" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "New chat" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Start chat" }).ClickAsync();
        var chosen = page.Locator("input[type=file]");
        var attached = page.GetByRole(AriaRole.List, new() { Name = "Attached" }).GetByRole(AriaRole.Listitem);
        var send = page.GetByRole(AriaRole.Button, new() { Name = "Send" });

        // A file alone is a message, and one added by mistake is taken off again.
        await chosen.SetInputFilesAsync([Upload("meeting notes.txt", "text/plain", "what was said"u8), Upload("mistake.txt", "text/plain", "x"u8)]);
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove mistake.txt" }).ClickAsync();
        await Assertions.Expect(attached).ToHaveCountAsync(1);
        await page.GetByLabel("Message").FillAsync("Here are the notes, send me the report");
        // A new chat's screen gives way to the chat once its first message has gone, so nothing is written there meanwhile.
        var held = await HoldUploadsAsync(page);
        await send.ClickAsync();
        await Assertions.Expect(page.GetByLabel("Message")).Not.ToBeEditableAsync();
        held.SetResult();

        await Assertions.Expect(page.Locator(".me")).ToContainTextAsync("meeting notes.txt");
        await Assertions.Expect(page.Locator(".me")).Not.ToContainTextAsync("Received file");
        Assert.Equal("what was said", await File.ReadAllTextAsync(Path.Combine(folder, "received", "meeting notes.txt"), Cancellation));
        var report = page.Locator(".file").Filter(new() { HasText = "report.txt" });
        await Assertions.Expect(report).ToContainTextAsync("This week's");
        var download = await page.RunAndWaitForDownloadAsync(() => report.GetByRole(AriaRole.Link, new() { Name = "Save" }).ClickAsync());
        Assert.Equal("report.txt", download.SuggestedFilename);
        Assert.Equal("the report", await File.ReadAllTextAsync(await download.PathAsync(), Cancellation));

        // A picture goes with its message, and what the agent writes is listed with the chat's files.
        await chosen.SetInputFilesAsync(Upload("dot.png", "image/png", Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==")));
        await page.GetByLabel("Message").FillAsync("write it down");
        // In a chat that is there already, what is written and attached while a file goes is for the next message.
        held = await HoldUploadsAsync(page);
        await send.ClickAsync();
        await page.GetByLabel("Message").FillAsync("write it down and then stop");
        await chosen.SetInputFilesAsync(Upload("later.txt", "text/plain", "later"u8));
        held.SetResult();
        await Assertions.Expect(page.GetByLabel("Message")).ToHaveValueAsync("and then stop");
        await Assertions.Expect(attached).ToHaveTextAsync(["later.txt"]);
        await page.GetByRole(AriaRole.Button, new() { Name = "Remove later.txt" }).ClickAsync();
        await page.GetByLabel("Message").FillAsync("");
        await Assertions.Expect(page.GetByRole(AriaRole.Img, new() { Name = "Sent with the message" })).ToBeVisibleAsync();
        // The picture is a file the agent can use as well, and is not named beside itself.
        Assert.True(File.Exists(Path.Combine(folder, "received", "dot.png")));
        await Assertions.Expect(page.Locator(".me").Last).Not.ToContainTextAsync("dot.png");
        await page.GetByRole(AriaRole.Button, new() { Name = "Yes", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator(".it")).ToHaveCountAsync(2);
        await page.GetByRole(AriaRole.Button, new() { Name = "Chat menu" }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Link).First).ToContainTextAsync("4 in this chat");
        await page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Link).First.ClickAsync();
        var made = page.GetByRole(AriaRole.Region, new() { Name = "Made here" }).GetByRole(AriaRole.Link);
        var sent = page.GetByRole(AriaRole.Region, new() { Name = "Sent by you" }).GetByRole(AriaRole.Link);
        await Assertions.Expect(made).ToContainTextAsync(["summary.md", "report.txt"]);
        await Assertions.Expect(sent).ToContainTextAsync(["dot.png", "meeting notes.txt"]);
        await page.GetByRole(AriaRole.Button, new() { Name = "Sent by you" }).ClickAsync();
        await Assertions.Expect(made).ToHaveCountAsync(0);
        await sent.Last.ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Level = 1 })).ToContainTextAsync("meeting notes.txt");
        await page.GoBackAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Back" }).ClickAsync();

        // What is stored shows the same as what was watched.
        await page.ReloadAsync();
        await Assertions.Expect(report).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator(".me").First).ToContainTextAsync("meeting notes.txt");
        Assert.Equal(0, await page.Locator(".scroll").EvaluateAsync<int>("box => box.scrollWidth - box.clientWidth"));
        await page.ScreenshotAsync(new() { Path = Path.Combine(Path.GetTempPath(), "enkidu-phone-files.png") });

        // A chat whose pictures arrive after its words still opens at its end.
        var tall = await page.EvaluateAsync<string>(
            "() => { const drawn = document.createElement('canvas'); drawn.width = 300; drawn.height = 900; return drawn.toDataURL().split(',')[1]; }");
        await chosen.SetInputFilesAsync(Upload("tall.png", "image/png", Convert.FromBase64String(tall)));
        await send.ClickAsync();
        // Its reply is the third, and with it the message is stored and nothing is running.
        await Assertions.Expect(page.Locator(".it")).ToHaveCountAsync(3);
        var drawnFirst = new TaskCompletionSource();
        await page.RouteAsync("**/images/*", async route =>
        {
            await drawnFirst.Task;
            await route.ContinueAsync();
        });
        await page.ReloadAsync(new() { WaitUntil = WaitUntilState.DOMContentLoaded });
        await Assertions.Expect(page.Locator(".it")).ToHaveCountAsync(3);
        drawnFirst.SetResult();
        await page.WaitForFunctionAsync(
            "() => document.images.length > 1 && [...document.images].every(image => image.complete && image.naturalHeight > 0)");
        await page.WaitForFunctionAsync(
            "() => { const box = document.querySelector('.scroll'); return box.scrollHeight - box.scrollTop - box.clientHeight < 2; }",
            null,
            new() { Timeout = 5000 });

        // What is typed and attached stays when the screen turns to a computer's width, where a dropped file is attached.
        await page.GetByLabel("Message").FillAsync("half written");
        await chosen.SetInputFilesAsync(Upload("kept.txt", "text/plain", "kept"u8));
        await page.SetViewportSizeAsync(1280, 800);
        var thread = page.Locator(".wide-app .thread");
        await Assertions.Expect(thread.Locator(".file").First).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByLabel("Message")).ToHaveValueAsync("half written");
        await Assertions.Expect(attached).ToContainTextAsync("kept.txt");
        var dropped = await page.EvaluateHandleAsync(
            "() => { const data = new DataTransfer(); data.items.add(new File(['x'], 'dropped.txt', { type: 'text/plain' })); return data; }");
        await thread.DispatchEventAsync("drop", new { dataTransfer = dropped });
        await Assertions.Expect(attached).ToContainTextAsync(["kept.txt", "dropped.txt"]);
        await page.ScreenshotAsync(new() { Path = Path.Combine(Path.GetTempPath(), "enkidu-wide-files.png") });
        Assert.Empty(refused);
    }

    [Fact]
    public async Task A_file_is_opened_over_the_screen_and_shut_again()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        using var model = new StubOpenRouter(
            TestPorts.Next(),
            "Done.",
            said => said.Contains("the notes", StringComparison.Ordinal) ? ("send_file", """{"path":"notes.md"}""")
                : said.Contains("the totals", StringComparison.Ordinal) ? ("send_file", """{"path":"totals.csv"}""")
                : null,
            sees: true);
        var (_, page, refused, _) = await PairAsync(browser, model);
        var folder = Directory.CreateDirectory(Path.Combine(_home.Paths.FilesDirectory, "chat")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "notes.md"), "# The plan\n\nOne thing is **left**.", Cancellation);
        await File.WriteAllTextAsync(
            Path.Combine(folder, "totals.csv"),
            "name,note\nfirst,\"two, and more\"\n" + string.Concat(Enumerable.Range(1, 1200).Select(row => $"row,{row}\n")),
            Cancellation);
        await page.GetByRole(AriaRole.Link, new() { Name = "Chats" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "New chat" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Start chat" }).ClickAsync();
        var message = page.GetByLabel("Message");
        var send = page.GetByRole(AriaRole.Button, new() { Name = "Send" });

        await message.FillAsync("send me the notes");
        await send.ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Open notes.md" }).ClickAsync();
        var notes = page.GetByRole(AriaRole.Dialog, new() { Name = "notes.md" });
        await Assertions.Expect(notes.GetByRole(AriaRole.Heading, new() { Name = "The plan" })).ToBeVisibleAsync();
        var download = await page.RunAndWaitForDownloadAsync(() => notes.GetByRole(AriaRole.Link, new() { Name = "Save" }).ClickAsync());
        Assert.Equal("notes.md", download.SuggestedFilename);
        // What a phone's back gesture does.
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(notes).ToHaveCountAsync(0);

        await message.FillAsync("send me the totals");
        await send.ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Open totals.csv" }).ClickAsync();
        var totals = page.GetByRole(AriaRole.Dialog, new() { Name = "totals.csv" });
        await Assertions.Expect(totals.GetByRole(AriaRole.Cell, new() { Name = "two, and more" })).ToBeVisibleAsync();
        await Assertions.Expect(totals.GetByRole(AriaRole.Row)).ToHaveCountAsync(1000);
        await Assertions.Expect(totals).ToContainTextAsync("The rest is in the saved file.");
        await page.ScreenshotAsync(new() { Path = Path.Combine(Path.GetTempPath(), "enkidu-phone-viewer-table.png") });
        await totals.GetByRole(AriaRole.Button, new() { Name = "Back" }).ClickAsync();
        await Assertions.Expect(totals).ToHaveCountAsync(0);

        var drawn = await page.EvaluateAsync<string>("""
            () => {
                const canvas = Object.assign(document.createElement('canvas'), { width: 600, height: 400 });
                const pen = canvas.getContext('2d');
                pen.fillStyle = '#d9705a';
                pen.fillRect(0, 0, 600, 400);
                return canvas.toDataURL().split(',')[1];
            }
            """);
        await page.Locator("input[type=file]").SetInputFilesAsync(Upload("sky.png", "image/png", Convert.FromBase64String(drawn)));
        await message.FillAsync("the sky today");
        await send.ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Open picture" }).ClickAsync();
        var picture = page.GetByRole(AriaRole.Dialog, new() { Name = "picture.png" });
        var shown = picture.GetByRole(AriaRole.Img);
        await Assertions.Expect(shown).ToBeVisibleAsync();
        var fitted = await WidthOf(shown);

        // The message's menu is for the message, not for its picture while that is open.
        await shown.ClickAsync(new() { Button = MouseButton.Right });
        await Assertions.Expect(page.Locator("dialog.menu")).ToHaveCountAsync(0);

        // Twice pressed it is drawn larger, and twice more it fits again.
        await shown.DblClickAsync();
        await WidthBecomesAsync(shown, width => width > fitted * 2);
        await shown.DblClickAsync();
        await WidthBecomesAsync(shown, width => width < fitted * 1.1);

        // The wheel with Ctrl, which is also what a touchpad's pinch sends, enlarges it.
        await shown.HoverAsync();
        await page.Keyboard.DownAsync("Control");
        await page.Mouse.WheelAsync(0, -200);
        await page.Keyboard.UpAsync("Control");
        await WidthBecomesAsync(shown, width => width > fitted * 2);
        await shown.DblClickAsync();
        await WidthBecomesAsync(shown, width => width < fitted * 1.1);

        // Two fingers drawn apart enlarge it.
        await PinchAsync(page, from: 40, to: 120);
        await WidthBecomesAsync(shown, width => width > fitted * 2);
        await page.ScreenshotAsync(new() { Path = Path.Combine(Path.GetTempPath(), "enkidu-phone-viewer-picture.png") });
        Assert.Empty(refused);
    }

    [Fact]
    public async Task A_PDF_of_several_pages_is_read_and_enlarged()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        using var model = new StubOpenRouter(
            TestPorts.Next(),
            "Done.",
            said => said.Contains("the pages", StringComparison.Ordinal) ? ("send_file", """{"path":"pages.pdf"}""")
                : said.Contains("the broken one", StringComparison.Ordinal) ? ("send_file", """{"path":"broken.pdf"}""")
                : null);
        var (_, page, refused, _) = await PairAsync(browser, model);
        var folder = Directory.CreateDirectory(Path.Combine(_home.Paths.FilesDirectory, "chat")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "pages.pdf"), Pdf(5), Cancellation);
        await File.WriteAllTextAsync(Path.Combine(folder, "broken.pdf"), "not a PDF at all", Cancellation);
        await page.GetByRole(AriaRole.Link, new() { Name = "Chats" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "New chat" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Start chat" }).ClickAsync();
        var message = page.GetByLabel("Message");
        var send = page.GetByRole(AriaRole.Button, new() { Name = "Send" });

        await message.FillAsync("send me the pages");
        await send.ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Open pages.pdf" }).ClickAsync();
        var viewer = page.GetByRole(AriaRole.Dialog, new() { Name = "pages.pdf" });
        var first = viewer.GetByRole(AriaRole.Img, new() { Name = "Page 1 of 5" });
        var last = viewer.GetByRole(AriaRole.Img, new() { Name = "Page 5 of 5" });
        await DrawnAsync(first);
        await Assertions.Expect(viewer).ToContainTextAsync("1 of 5");
        Assert.True((await viewer.GetByText("1 of 5").BoundingBoxAsync())!.Height < 40, "The page count is a small label.");
        // A page far below is not drawn until it is come near.
        Assert.Equal(0, await PixelsAcrossAsync(last));
        await page.ScreenshotAsync(new() { Path = Path.Combine(Path.GetTempPath(), "enkidu-phone-viewer-pdf.png") });

        // Turned to a wider screen, a page is drawn again for that width, so it stays sharp.
        var narrow = await PixelsAcrossAsync(first);
        await page.SetViewportSizeAsync(800, 800);
        await UntilAsync(async () => await PixelsAcrossAsync(first) > narrow * 1.8, "The page was not drawn for the wider screen.");
        await page.SetViewportSizeAsync(360, 800);
        await UntilAsync(async () => await PixelsAcrossAsync(first) == narrow, "The page was not drawn for the narrow screen.");

        await last.ScrollIntoViewIfNeededAsync();
        await DrawnAsync(last);
        await Assertions.Expect(viewer).ToContainTextAsync("5 of 5");
        await UntilAsync(async () => await PixelsAcrossAsync(first) == 0, "The first page stayed drawn.");

        // Enlarged, a page is drawn again with as many more pixels, so it stays sharp.
        var (width, pixels) = (await WidthOf(last), await PixelsAcrossAsync(last));
        await PinchAsync(page, from: 40, to: 80);
        await WidthBecomesAsync(last, now => now > width * 1.8);
        await UntilAsync(async () => await PixelsAcrossAsync(last) > pixels * 1.8, "The page was not drawn again.");
        await page.ScreenshotAsync(new() { Path = Path.Combine(Path.GetTempPath(), "enkidu-phone-viewer-pdf-large.png") });
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(viewer).ToHaveCountAsync(0);

        await message.FillAsync("send me the broken one");
        await send.ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Open broken.pdf" }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Dialog, new() { Name = "broken.pdf" })).ToContainTextAsync("It could not be opened.");
        Assert.Empty(refused);
    }

    // A PDF of that many pages, each saying its number in a font that the file names and does not carry.
    private static string Pdf(int pages)
    {
        List<string> objects = ["<< /Type /Catalog /Pages 2 0 R >>", "", "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"];
        var kids = new List<string>();
        for (var number = 1; number <= pages; number++)
        {
            var said = $"BT /F1 48 Tf 40 700 Td (Page {number}) Tj ET";
            kids.Add($"{objects.Count + 1} 0 R");
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents {objects.Count + 2} 0 R >>");
            objects.Add($"<< /Length {said.Length} >>\nstream\n{said}\nendstream");
        }

        objects[1] = $"<< /Type /Pages /Count {pages} /Kids [{string.Join(' ', kids)}] >>";
        var file = new StringBuilder("%PDF-1.4\n");
        var places = new List<int>();
        for (var number = 1; number <= objects.Count; number++)
        {
            places.Add(file.Length);
            file.Append($"{number} 0 obj\n{objects[number - 1]}\nendobj\n");
        }

        var table = file.Length;
        file.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        places.ForEach(place => file.Append($"{place:D10} 00000 n \n"));
        return file.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n").ToString();
    }

    // How many pixels across a page's canvas has; none while it is not drawn.
    private static Task<int> PixelsAcrossAsync(ILocator page) =>
        page.EvaluateAsync<int>("box => box.querySelector('canvas').width");

    // Waits until there is ink on a page.
    private static Task DrawnAsync(ILocator page) => UntilAsync(
        () => page.EvaluateAsync<bool>("""
            box => {
                const canvas = box.querySelector('canvas');
                return canvas.width > 0 && canvas.getContext('2d').getImageData(0, 0, canvas.width, canvas.height).data
                    .some((value, index) => index % 4 === 0 && value < 100);
            }
            """),
        "Nothing was drawn on the page.");

    private static async Task UntilAsync(Func<Task<bool>> done, string otherwise)
    {
        for (var tried = 0; !await done(); tried++)
        {
            Assert.True(tried < 200, otherwise);
            await Task.Delay(50, Cancellation);
        }
    }

    private static async Task<float> WidthOf(ILocator element) => (await element.BoundingBoxAsync())!.Width;

    private static async Task WidthBecomesAsync(ILocator element, Func<float, bool> wanted)
    {
        for (var tried = 0; !wanted(await WidthOf(element)); tried++)
        {
            Assert.True(tried < 100, $"The width stayed {await WidthOf(element)}.");
            await Task.Delay(50, Cancellation);
        }
    }

    // Two fingers on the middle of the screen, that far to each side of it at the start and at the end.
    private static async Task PinchAsync(IPage page, int from, int to)
    {
        var session = await page.Context.NewCDPSessionAsync(page);
        async Task Touch(string type, int? apart) => await session.SendAsync("Input.dispatchTouchEvent", new()
        {
            ["type"] = type,
            ["touchPoints"] = apart is { } half
                ? new object[] { new { x = 180 - half, y = 400, id = 1 }, new { x = 180 + half, y = 400, id = 2 } }
                : Array.Empty<object>(),
        });
        await Touch("touchStart", from);
        for (var step = 1; step <= 5; step++)
        {
            await Touch("touchMove", from + (to - from) * step / 5);
        }

        await Touch("touchEnd", null);
    }

    // Keeps files from arriving until the result is set.
    [Fact]
    public async Task A_chat_is_managed_from_its_menu()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        using var model = new StubOpenRouter(TestPorts.Next(), "Noted.");
        var (_, page, refused, _) = await PairAsync(browser, model);
        var places = page.GetByRole(AriaRole.Navigation, new() { Name = "Places" });
        var chats = page.GetByRole(AriaRole.Navigation, new() { Name = "Chats" });
        var heading = page.GetByRole(AriaRole.Heading, new() { Level = 1 });
        ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        async Task Menu(string row)
        {
            await Button("Chat menu").ClickAsync();
            await Button(row).ClickAsync();
        }

        async Task StartAsync(string said)
        {
            await Button("New chat").ClickAsync();
            await Button("Start chat").ClickAsync();
            // Else the words can go into the box of the chat that was open.
            await Assertions.Expect(page.Locator(".it")).ToHaveCountAsync(0);
            await page.GetByLabel("Message").FillAsync(said);
            await Button("Send").ClickAsync();
            await Assertions.Expect(page.Locator(".it")).ToContainTextAsync("Noted.");
        }

        async Task RenameAsync(string title)
        {
            await Menu("Rename");
            await page.GetByLabel("Title").FillAsync(title);
            await Button("Save").ClickAsync();
            await Assertions.Expect(heading).ToContainTextAsync(title);
        }

        await places.GetByRole(AriaRole.Link, new() { Name = "Chats" }).ClickAsync();
        await StartAsync("Remember the tide table");
        await RenameAsync("Tides");

        await Button("Chat menu").ClickAsync();
        Assert.Equal(0, await page.Locator("dialog").EvaluateAsync<int>("box => box.scrollWidth - box.clientWidth"));
        var download = await page.RunAndWaitForDownloadAsync(() => page.GetByRole(AriaRole.Link, new() { Name = "Export" }).ClickAsync());
        Assert.Equal("Tides.md", download.SuggestedFilename);
        Assert.Contains("Remember the tide table", await File.ReadAllTextAsync((await download.PathAsync())!, Cancellation));

        // Put away, it leaves the list and is found with the archived ones, from where it is brought back.
        await Menu("Archive");
        await Assertions.Expect(page.GetByText("No chats yet.")).ToBeVisibleAsync();
        await Button("Archived").ClickAsync();
        await chats.GetByRole(AriaRole.Link, new() { Name = "Tides" }).ClickAsync();
        await Assertions.Expect(heading).ToContainTextAsync("Enkidu");
        await Menu("Unarchive");
        await Button("Back").ClickAsync();
        await Button("Active").ClickAsync();
        await chats.GetByRole(AriaRole.Link, new() { Name = "Tides" }).ClickAsync();

        // Deleting asks first.
        await Menu("Delete chat");
        await Button("Delete for good").ClickAsync();
        await Assertions.Expect(page.GetByText("No chats yet.")).ToBeVisibleAsync();

        // At a computer's width the list beside the chat follows.
        await page.SetViewportSizeAsync(1280, 800);
        await StartAsync("And the moon");
        await RenameAsync("Moon");
        await Assertions.Expect(chats).ToContainTextAsync("Moon");
        await Menu("Delete chat");
        await Button("Delete for good").ClickAsync();
        await Assertions.Expect(page.GetByText("Choose a chat, or start one.")).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByText("No chats yet.")).ToBeVisibleAsync();

        // Held in the list, a chat is renamed, put away, brought back and deleted without being opened first.
        var held = page.GetByRole(AriaRole.Dialog, new() { Name = "Chat", Exact = true });
        async Task HoldAsync(string title, string choice)
        {
            await chats.GetByRole(AriaRole.Link, new() { Name = title }).ClickAsync(new() { Button = MouseButton.Right });
            await held.GetByRole(choice == "Export" ? AriaRole.Link : AriaRole.Button, new() { Name = choice, Exact = true }).ClickAsync();
            await Assertions.Expect(held).ToHaveCountAsync(0);
        }

        await StartAsync("The spring tides");
        await RenameAsync("Springs");
        await HoldAsync("Springs", "Rename");
        await page.GetByLabel("Title").FillAsync("Neaps");
        await Button("Save").ClickAsync();
        await Assertions.Expect(chats).ToContainTextAsync("Neaps");
        await Assertions.Expect(heading).ToContainTextAsync("Neaps");

        var saved = await page.RunAndWaitForDownloadAsync(() => HoldAsync("Neaps", "Export"));
        Assert.Equal("Neaps.md", saved.SuggestedFilename);

        await HoldAsync("Neaps", "Archive");
        await Assertions.Expect(page.GetByText("Choose a chat, or start one.")).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByText("No chats yet.")).ToBeVisibleAsync();
        await Button("Archived").ClickAsync();
        await HoldAsync("Neaps", "Unarchive");
        await Assertions.Expect(page.GetByText("Nothing is archived.")).ToBeVisibleAsync();
        await Button("Active").ClickAsync();

        // At a phone's width the menu of a row near the foot of the screen stays on it.
        await page.SetViewportSizeAsync(360, 300);
        var row = chats.GetByRole(AriaRole.Link, new() { Name = "Neaps" });
        await row.ClickAsync(new() { Button = MouseButton.Right });
        var pop = held.Locator(".pop");
        var box = (await pop.BoundingBoxAsync())!;
        Assert.InRange(box.X, 0, 360 - box.Width);
        Assert.InRange(box.Y, 0, 300 - box.Height);
        await held.GetByRole(AriaRole.Button, new() { Name = "Delete" }).ClickAsync();
        await Button("Delete for good").ClickAsync();
        await Assertions.Expect(page.GetByText("No chats yet.")).ToBeVisibleAsync();

        // Several are put away at once, and deleted at once, which asks how many.
        await page.SetViewportSizeAsync(1280, 800);
        var actions = page.GetByRole(AriaRole.Toolbar);
        await StartAsync("The first of several");
        await StartAsync("The second of several");
        await Button("Select").ClickAsync();
        await Button("All").ClickAsync();
        await actions.GetByRole(AriaRole.Button, new() { Name = "Archive" }).ClickAsync();
        await Assertions.Expect(page.GetByText("No chats yet.")).ToBeVisibleAsync();
        await Button("Archived").ClickAsync();
        await Button("Select").ClickAsync();
        await Button("All").ClickAsync();
        await actions.GetByRole(AriaRole.Button, new() { Name = "Delete" }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Dialog)).ToContainTextAsync("Delete 2 chats and everything in them?");
        await Button("Delete for good").ClickAsync();
        await Assertions.Expect(page.GetByText("Nothing is archived.")).ToBeVisibleAsync();
        Assert.Empty(refused);
    }

    // Chats have their own test of this, and suggestions theirs.
    [Fact]
    public async Task A_server_is_signed_in_to_from_its_screen_and_signed_out_of_from_the_accounts()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        using var model = new StubOpenRouter(TestPorts.Next(), "Noted.");
        var (_, page, refused, _) = await PairAsync(browser, model);
        ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        ILocator Row(string name) => page.Locator(".row").Filter(new() { HasText = name });
        var (server, url) = await StubMcp.StartHttpAsync(folder: AppContext.BaseDirectory, signIn: true);
        try
        {
            Directory.CreateDirectory(_home.Paths.Home);
            await File.WriteAllTextAsync(_home.Paths.McpFile, $"servers:\n  notes:\n    url: {url}\n", Cancellation);
            await page.ReloadAsync();
            await page.EvaluateAsync("() => { location.hash = '/connection/notes'; }");

            await Button("Sign in").ClickAsync();
            // The other service's page agrees at once and sends the browser back.
            await Assertions.Expect(page.GetByText("Signed in to 127.0.0.1.")).ToBeVisibleAsync();
            await page.GetByRole(AriaRole.Link, new() { Name = "Back to Enkidu" }).ClickAsync();
            await Assertions.Expect(Row("notes")).ToContainTextAsync("connected");

            await Row("notes").ClickAsync(new() { Button = MouseButton.Right });
            await page.GetByRole(AriaRole.Dialog, new() { Name = "Account", Exact = true })
                .GetByRole(AriaRole.Button, new() { Name = "Sign out", Exact = true })
                .ClickAsync();
            await Button("Sign out").ClickAsync();
            await Assertions.Expect(Row("notes")).ToHaveCountAsync(0);
            Assert.Empty(refused);
        }
        finally
        {
            server.Kill();
            server.Dispose();
        }
    }

    [Fact]
    public async Task Google_is_connected_from_its_screen_a_mail_is_sent_after_one_yes_and_it_is_disconnected()
    {
        SkipWithoutTheApp();
        var (google, url) = await StubMcp.StartHttpAsync(folder: AppContext.BaseDirectory, google: true);
        try
        {
            _google = url[..^"/mcp".Length];
            using var playwright = await Playwright.CreateAsync();
            await using var browser = await LaunchAsync(playwright);
            using var model = new StubOpenRouter(
                TestPorts.Next(), "It is done.",
                said => said.Contains("mail Priya", StringComparison.Ordinal) ? ("use_server", """{"name":"gmail"}""") : null,
                after: said => said.Contains("search_threads", StringComparison.Ordinal)
                    ? ("gmail__send_message", """{"to":"priya@example.com","subject":"Thursday at 3"}""")
                    : null);
            var (_, page, refused, _) = await PairAsync(browser, model);
            ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
            ILocator Row(string name) => page.Locator(".row").Filter(new() { HasText = name });
            ILocator Part(string name) => page.GetByRole(AriaRole.Switch, new() { Name = name });
            async Task BackAsync()
            {
                await Assertions.Expect(page.GetByText("Signed in to Google.")).ToBeVisibleAsync();
                await page.GetByRole(AriaRole.Link, new() { Name = "Back to Enkidu" }).ClickAsync();
            }

            await page.EvaluateAsync("() => { location.hash = '/accounts'; }");
            await Assertions.Expect(Row("Google")).ToContainTextAsync("Gmail, Drive and Calendar");
            await Row("Google").ClickAsync();
            await Assertions.Expect(page.GetByText("/oauth/callback")).ToBeVisibleAsync();
            await page.GetByLabel("Client ID").FillAsync("stub-client");
            await page.GetByLabel("Client secret").FillAsync("stub-secret");
            await Part("Drive").ClickAsync();
            await Button("Sign in with Google").ClickAsync();
            await BackAsync();
            await Assertions.Expect(Row("Google")).ToContainTextAsync("someone@example.com · Gmail, Calendar");

            // A part that was never granted is added by signing in again, with the client already stored.
            await Row("Google").ClickAsync();
            await Assertions.Expect(Part("Drive")).ToContainTextAsync("sign in again to add it");
            await Part("Drive").ClickAsync();
            await BackAsync();
            await Row("Google").ClickAsync();
            await Assertions.Expect(Part("Drive")).ToHaveAttributeAsync("aria-checked", "true");
            await Part("Calendar").ClickAsync();
            await Assertions.Expect(Part("Calendar")).ToHaveAttributeAsync("aria-checked", "false");

            await page.EvaluateAsync("() => { location.hash = '/chats'; }");
            await Button("New chat").ClickAsync();
            await Button("Start chat").ClickAsync();
            await page.GetByLabel("Message").FillAsync("mail Priya");
            await Button("Send").ClickAsync();
            await Assertions.Expect(page.GetByText("Thursday at 3", new() { Exact = false }).Last).ToBeVisibleAsync();
            await Button("Send it").ClickAsync();
            await Assertions.Expect(page.Locator(".it").Filter(new() { HasText = "It is done." })).ToBeVisibleAsync();
            Assert.Contains(model.Requests, request => request.Body.Contains("sent to priya@example.com", StringComparison.Ordinal));

            await page.EvaluateAsync("() => { location.hash = '/skills'; }");
            await Assertions.Expect(Row("gmail")).ToContainTextAsync("your Google account");
            await page.EvaluateAsync("() => { location.hash = '/accounts/google'; }");
            await Button("Disconnect").ClickAsync();
            await page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Button, new() { Name = "Disconnect", Exact = true }).ClickAsync();
            await Assertions.Expect(page.GetByLabel("Client ID")).ToBeVisibleAsync();
            Assert.Empty(refused);
        }
        finally
        {
            google.Kill();
            google.Dispose();
        }
    }

    [Fact]
    public async Task Microsoft_is_connected_by_its_code_a_mail_is_sent_after_one_yes_and_it_is_disconnected()
    {
        SkipWithoutTheApp();
        var (microsoft, url) = await StubMcp.StartHttpAsync(folder: AppContext.BaseDirectory, microsoft: true);
        try
        {
            _microsoft = url[..^"/mcp".Length];
            using var playwright = await Playwright.CreateAsync();
            await using var browser = await LaunchAsync(playwright);
            using var model = new StubOpenRouter(
                TestPorts.Next(), "It is done.",
                said => said.Contains("mail Priya", StringComparison.Ordinal) ? ("use_server", """{"name":"outlook"}""") : null,
                after: said => said.Contains("search_messages", StringComparison.Ordinal)
                    ? ("outlook__send_message", """{"to":["priya@example.com"],"subject":"Thursday at 3","body":"See you then."}""")
                    : null);
            var (_, page, refused, _) = await PairAsync(browser, model);
            ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
            ILocator Row(string name) => page.Locator(".row").Filter(new() { HasText = name });
            ILocator Part(string name) => page.GetByRole(AriaRole.Switch, new() { Name = name });

            await page.EvaluateAsync("() => { location.hash = '/accounts'; }");
            await Assertions.Expect(Row("Microsoft")).ToContainTextAsync("Outlook, its calendar and OneDrive");
            await Row("Microsoft").ClickAsync();
            await page.GetByLabel("Application (client) ID").FillAsync("stub-client");
            await Button("Sign in with Microsoft").ClickAsync();
            await Assertions.Expect(page.GetByText("STUB-CODE")).ToBeVisibleAsync();
            await Assertions.Expect(page.GetByText("Waiting for you")).ToBeVisibleAsync();

            // The user types the code on Microsoft's own page, and the screen moves on by itself.
            using (var there = new HttpClient())
            {
                (await there.PostAsync($"{_microsoft}/approve", content: null, TestContext.Current.CancellationToken)).EnsureSuccessStatusCode();
            }

            await Assertions.Expect(page.GetByText("someone@outlook.com")).ToBeVisibleAsync();
            await Part("Outlook Calendar").ClickAsync();
            await Assertions.Expect(Part("Outlook Calendar")).ToHaveAttributeAsync("aria-checked", "false");

            await page.EvaluateAsync("() => { location.hash = '/chats'; }");
            await Button("New chat").ClickAsync();
            await Button("Start chat").ClickAsync();
            await page.GetByLabel("Message").FillAsync("mail Priya");
            await Button("Send").ClickAsync();
            await Assertions.Expect(page.GetByText("To: priya@example.com", new() { Exact = false }).Last).ToBeVisibleAsync();
            await Button("Send it").ClickAsync();
            await Assertions.Expect(page.Locator(".it").Filter(new() { HasText = "It is done." })).ToBeVisibleAsync();
            Assert.Contains(model.Requests, request => request.Body.Contains("Sent.", StringComparison.Ordinal));

            await page.EvaluateAsync("() => { location.hash = '/skills'; }");
            await Assertions.Expect(Row("outlook")).ToContainTextAsync("your Microsoft account");
            await page.EvaluateAsync("() => { location.hash = '/accounts/microsoft'; }");
            await Button("Disconnect").ClickAsync();
            await page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Button, new() { Name = "Disconnect", Exact = true }).ClickAsync();
            await Assertions.Expect(page.GetByLabel("Application (client) ID")).ToBeVisibleAsync();
            Assert.Empty(refused);
        }
        finally
        {
            microsoft.Kill();
            microsoft.Dispose();
        }
    }

    [Fact]
    public async Task Every_list_offers_what_can_be_done_to_a_held_row()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        using var model = new StubOpenRouter(TestPorts.Next(), "Noted.");
        var (_, page, refused, _) = await PairAsync(browser, model);
        ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        ILocator Row(string name) => page.Locator(".row").Filter(new() { HasText = name });
        ILocator Part(string name) => page.GetByRole(AriaRole.Region, new() { Name = name });
        var said = page.GetByRole(AriaRole.Status);
        var head = page.Locator(".pane header .title");
        Task GoAsync(string to) => page.EvaluateAsync("to => { location.hash = to; }", to);
        async Task ChooseAsync(string row, string menu, string choice)
        {
            await Row(row).ClickAsync(new() { Button = MouseButton.Right });
            await page.GetByRole(AriaRole.Dialog, new() { Name = menu, Exact = true })
                .GetByRole(AriaRole.Button, new() { Name = choice, Exact = true })
                .ClickAsync();
        }

        string Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }

        await RunAsync("tasks", "add", "nightly", "--title", "Nightly", "--prompt", "tidy up", "--cron", "0 2 * * *");
        var report = Write(Path.Combine(_home.Paths.FilesDirectory, "chat", "report.txt"), "the report");
        var notes = Write(Path.Combine(_home.Paths.KnowledgeDirectoryOf(null), "notes.md"), "---\ndescription: Notes.\n---\nKept.\n");
        var scout = Write(Path.Combine(_home.Paths.AgentsDirectory, "scout", "AGENT.md"), "---\nname: scout\ndescription: Scouts.\n---\n");
        Write(
            Path.Combine(_home.Paths.SpacesDirectory, "trips", "SPACE.md"), $"---\nid: {Guid.CreateVersion7()}\nname: trips\ndescription: Trips.\n---\n");
        Write(_home.Paths.McpFile, "servers:\n  far:\n    url: https://example.com/mcp\n");
        var hello = Write(Path.Combine(_home.Paths.ToolsDirectory, "hello", "TOOL.md"), "---\nname: hello\ndescription: Greets.\ncommand: [sh, run.sh]\n---\n");
        var other = Write(
            Path.Combine(_home.Paths.FilesDirectory, "chat", "other", "TOOL.md"), "---\nname: other\ndescription: Another.\ncommand: [sh, run.sh]\n---\n");
        await page.ReloadAsync();

        await GoAsync("/tasks");
        await ChooseAsync("nightly", "Task", "Release");
        await Assertions.Expect(Part("Released")).ToContainTextAsync("nightly");
        await ChooseAsync("nightly", "Task", "Hold");
        await Assertions.Expect(Part("Held")).ToContainTextAsync("nightly");
        await ChooseAsync("nightly", "Task", "Remove");
        await Button("Remove it").ClickAsync();
        await Assertions.Expect(Row("nightly")).ToHaveCountAsync(0);
        await GoAsync("/removed");
        await ChooseAsync("nightly", "Removed", "Restore");
        await Assertions.Expect(Row("nightly")).ToHaveCountAsync(0);
        await GoAsync("/tasks");
        await Assertions.Expect(Part("Held")).ToContainTextAsync("nightly");

        await GoAsync("/files");
        await ChooseAsync("report.txt", "File", "Describe");
        await page.GetByLabel("What it holds").FillAsync("The yearly report.");
        await Button("Save").ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Dialog)).ToHaveCountAsync(0);
        await ChooseAsync("report.txt", "File", "Move");
        await page.GetByLabel("New path").FillAsync("chat/yearly.txt");
        await Button("Move it").ClickAsync();
        await Assertions.Expect(Row("yearly.txt")).ToHaveCountAsync(1);
        await ChooseAsync("yearly.txt", "File", "Remove");
        await Button("Remove it").ClickAsync();
        await Assertions.Expect(Row("yearly.txt")).ToHaveCountAsync(0);
        Assert.False(File.Exists(report));
        await GoAsync("/removed");
        await ChooseAsync("yearly.txt", "Removed", "Delete for good");
        await Button("Delete for good").ClickAsync();
        await Assertions.Expect(page.GetByText("Nothing has been removed.")).ToBeVisibleAsync();

        await GoAsync("/knowledge");
        await ChooseAsync("notes.md", "Document", "Remove");
        await Button("Remove it").ClickAsync();
        await Assertions.Expect(Row("notes.md")).ToHaveCountAsync(0);
        Assert.False(File.Exists(notes));
        await GoAsync("/changes");
        await ChooseAsync("notes", "Change", "Undo");
        await Button("Undo").ClickAsync();
        await Assertions.Expect(Row("undone")).ToHaveCountAsync(1);
        Assert.True(File.Exists(notes));

        await GoAsync("/agents");
        await ChooseAsync("scout", "Agent", "Rename");
        await page.GetByLabel("New name").FillAsync("ranger");
        await Button("Save the name").ClickAsync();
        await ChooseAsync("ranger", "Agent", "Remove");
        await Button("Remove it").ClickAsync();
        await Assertions.Expect(Row("ranger")).ToHaveCountAsync(0);
        Assert.False(File.Exists(scout));

        await GoAsync("/spaces");
        await ChooseAsync("trips", "Space", "Rename");
        await page.GetByLabel("New name").FillAsync("journeys");
        await Button("Save the name").ClickAsync();
        await ChooseAsync("journeys", "Space", "Remove");
        await Button("Remove it").ClickAsync();
        await Assertions.Expect(Row("journeys")).ToHaveCountAsync(0);

        await GoAsync("/skills");
        await ChooseAsync("far", "Tool or server", "Remove");
        await Button("Remove it").ClickAsync();
        await Assertions.Expect(said).ToContainTextAsync("far was removed.");
        await ChooseAsync("hello", "Tool or server", "Remove");
        await Button("Remove it").ClickAsync();
        await Assertions.Expect(said).ToContainTextAsync("hello was removed.");
        Assert.False(File.Exists(hello));
        await ChooseAsync("other", "Tool or server", "Read it");
        await Assertions.Expect(head).ToContainTextAsync("other");
        await Button("Back").ClickAsync();
        await ChooseAsync("other", "Tool or server", "Remove");
        await Button("Remove it").ClickAsync();
        await Assertions.Expect(said).ToContainTextAsync("other was removed.");
        Assert.False(File.Exists(other));

        await GoAsync("/vaultform");
        await page.GetByLabel("Name", new() { Exact = true }).FillAsync("github");
        await page.GetByLabel("Site").FillAsync("https://github.com");
        await page.GetByLabel("Username").FillAsync("octo");
        await page.GetByLabel("Password").FillAsync("a-password-for-the-test");
        await Button("Store").ClickAsync();
        await Assertions.Expect(page.Locator(".facts")).ToContainTextAsync("https://github.com");
        await GoAsync("/vault");
        await ChooseAsync("github", "Sign-in", "Remove");
        await Button("Remove it").ClickAsync();
        await Assertions.Expect(page.GetByText("No sign-ins are stored.")).ToBeVisibleAsync();
        Assert.Empty(refused);
    }

    [Fact]
    public async Task Several_rows_are_picked_and_dealt_with_at_once()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        using var model = new StubOpenRouter(TestPorts.Next(), "Noted.");
        var (_, page, refused, _) = await PairAsync(browser, model);
        ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        ILocator Row(string name) => page.Locator(".row").Filter(new() { HasText = name });
        ILocator Ticked(string name) => page.GetByRole(AriaRole.Checkbox).Filter(new() { HasText = name });
        var actions = page.GetByRole(AriaRole.Toolbar);
        var sheet = page.GetByRole(AriaRole.Dialog);
        var tabs = page.Locator(".tabs");
        var head = page.Locator(".bar .title");
        Task GoAsync(string to) => page.EvaluateAsync("to => { location.hash = to; }", to);
        ILocator Act(string name) => actions.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });

        var folder = Directory.CreateDirectory(Path.Combine(_home.Paths.FilesDirectory, "chat")).FullName;
        foreach (var name in new[] { "one.txt", "two.txt", "three.txt" })
        {
            await File.WriteAllTextAsync(Path.Combine(folder, name), name, Cancellation);
        }

        var tool = Directory.CreateDirectory(Path.Combine(_home.Paths.ToolsDirectory, "hello")).FullName;
        await File.WriteAllTextAsync(
            Path.Combine(tool, "TOOL.md"), "---\nname: hello\ndescription: Greets.\ncommand: [sh, run.sh]\n---\n", Cancellation);
        var draft = Directory.CreateDirectory(Path.Combine(folder, "other")).FullName;
        await File.WriteAllTextAsync(
            Path.Combine(draft, "TOOL.md"), "---\nname: other\ndescription: Another.\ncommand: [sh, run.sh]\n---\n", Cancellation);
        await RunAsync("tasks", "add", "nightly", "--title", "Nightly", "--prompt", "tidy up", "--cron", "0 2 * * *");
        await RunAsync("tasks", "add", "weekly", "--title", "Weekly", "--prompt", "tidy more", "--cron", "0 3 * * 1");
        await page.SetViewportSizeAsync(390, 844);
        await page.ReloadAsync();

        // Picking starts from the head of a list, and leaves what is not picked.
        await GoAsync("/files");
        await Button("Select").ClickAsync();
        await Assertions.Expect(Act("Remove")).ToBeDisabledAsync();
        await Ticked("one.txt").ClickAsync();
        await Ticked("two.txt").ClickAsync();
        await Assertions.Expect(head).ToHaveTextAsync("2 selected");
        await Act("Remove").ClickAsync();
        await Assertions.Expect(sheet).ToContainTextAsync("Remove 2 files?");
        await sheet.GetByRole(AriaRole.Button, new() { Name = "Remove" }).ClickAsync();
        await Assertions.Expect(Row("one.txt")).ToHaveCountAsync(0);
        await Assertions.Expect(Row("three.txt")).ToHaveCountAsync(1);

        // Or from a held row. One whose name is taken again is named as left.
        await File.WriteAllTextAsync(Path.Combine(folder, "one.txt"), "a later one", Cancellation);
        await GoAsync("/removed");
        await Row("two.txt").ClickAsync(new() { Button = MouseButton.Right });
        await sheet.GetByRole(AriaRole.Button, new() { Name = "Select", Exact = true }).ClickAsync();
        await Assertions.Expect(head).ToHaveTextAsync("1 selected");
        await Button("All").ClickAsync();
        await Assertions.Expect(head).ToHaveTextAsync("2 selected");
        await Act("Restore").ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("Left as they were: one.txt. Something else has that name now.");
        await Assertions.Expect(page.GetByRole(AriaRole.Status)).ToHaveTextAsync("Restored 1 thing.");
        await Button("Select").ClickAsync();
        await Button("All").ClickAsync();
        await Act("Delete for good").ClickAsync();
        await sheet.GetByRole(AriaRole.Button, new() { Name = "Delete for good" }).ClickAsync();
        await Assertions.Expect(page.GetByText("Nothing has been removed.")).ToBeVisibleAsync();

        // On a main screen the actions stand where a phone's places are.
        await GoAsync("/tasks");
        await Assertions.Expect(tabs).ToBeVisibleAsync();
        await Button("Select").ClickAsync();
        await Assertions.Expect(tabs).ToBeHiddenAsync();
        await Button("All").ClickAsync();
        await Act("Release").ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Region, new() { Name = "Released" }).GetByRole(AriaRole.Link)).ToHaveCountAsync(2);
        await Button("Select").ClickAsync();
        await Button("All").ClickAsync();
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(actions).ToHaveCountAsync(0);
        await Assertions.Expect(tabs).ToBeVisibleAsync();

        // One passkey prompt covers every tool that is removed.
        await GoAsync("/skills");
        await Button("Select").ClickAsync();
        await Button("All").ClickAsync();
        await Assertions.Expect(head).ToHaveTextAsync("2 selected");
        await Act("Remove").ClickAsync();
        await sheet.GetByRole(AriaRole.Button, new() { Name = "Remove" }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Status)).ToHaveTextAsync("Removed 2 tools.");
        Assert.False(Directory.Exists(tool));
        Assert.False(Directory.Exists(draft));
        Assert.Empty(refused);
    }

    [Fact]
    public async Task Older_chats_and_messages_are_read_as_their_end_comes_into_view()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        using var model = new StubOpenRouter(TestPorts.Next(), "Noted.");
        var (_, page, refused, _) = await PairAsync(browser, model);
        var space = Guid.CreateVersion7();
        var folder = Directory.CreateDirectory(Path.Combine(_home.Paths.SpacesDirectory, "trips")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "SPACE.md"), $"---\nid: {space}\nname: trips\ndescription: Travel.\n---\n", Cancellation);
        // Made as the app makes them, without its screens: one long chat, and after it more than a page of others, in a space.
        await page.EvaluateAsync(
            """
            async spaceId => {
              const send = async (path, body) =>
                (await fetch(path, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) })).json();
              // Each turn is waited for: a chat whose turn ends moves up its list, which then holds more than one page.
              const said = async (chat, content) => {
                await send(`/v1/conversations/${chat}/messages`, { content });
                while ((await (await fetch(`/v1/conversations/${chat}?turns=1`)).json()).active) {
                  await new Promise(done => setTimeout(done, 20));
                }
              };
              const long = (await send('/v1/conversations', {})).id;
              for (let one = 1; one <= 25; one++) {
                await said(long, `message ${one}`);
              }
              for (let one = 1; one <= 52; one++) {
                await said((await send('/v1/conversations', { spaceId })).id, `chat ${one}`);
              }
            }
            """,
            space.ToString());
        var chats = page.GetByRole(AriaRole.Navigation, new() { Name = "Chats" });
        var listed = chats.GetByRole(AriaRole.Link);
        await page.GetByRole(AriaRole.Navigation, new() { Name = "Places" }).GetByRole(AriaRole.Link, new() { Name = "Chats" }).ClickAsync();

        await Assertions.Expect(listed).ToHaveCountAsync(50);
        // A read that fails is said, with a way to try again.
        var further = new Regex("[?&]before=");
        await page.RouteAsync(further, route => route.AbortAsync());
        await page.GetByText("Loading older chats…").ScrollIntoViewIfNeededAsync();
        await Assertions.Expect(page.GetByText("Could not load older ones.")).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByText("Loading older chats…")).ToHaveCountAsync(0);
        await page.ScreenshotAsync(new() { Path = Path.Combine(Path.GetTempPath(), "enkidu-phone-older-failed.png") });
        await page.UnrouteAsync(further);
        await page.GetByRole(AriaRole.Button, new() { Name = "Try again" }).ClickAsync();
        await Assertions.Expect(listed).ToHaveCountAsync(53);
        await Assertions.Expect(page.GetByText("Loading older chats…")).ToHaveCountAsync(0);

        // What a search finds is read the same way.
        await page.GetByLabel("Search").FillAsync("chat");
        await Assertions.Expect(listed).ToHaveCountAsync(50);
        await page.GetByText("Loading older chats…").ScrollIntoViewIfNeededAsync();
        await Assertions.Expect(listed).ToHaveCountAsync(52);
        await page.GetByLabel("Search").FillAsync("");
        await Assertions.Expect(listed).ToHaveCountAsync(53);

        // The oldest, which only that reached, opens at its newest messages.
        await listed.Last.ClickAsync();
        var said = page.Locator(".me");
        await Assertions.Expect(said).ToHaveCountAsync(20);
        await Assertions.Expect(said.First).ToHaveTextAsync("message 6");
        await Assertions.Expect(said.Last).ToBeInViewportAsync();

        // What came before is read on the way up, and what was being read stays where it was.
        var was = await page.Locator(".scroll").EvaluateAsync<double>(
            "box => { box.scrollTop = 0; return box.querySelector('.me').getBoundingClientRect().y; }");
        await Assertions.Expect(said).ToHaveCountAsync(25);
        await Assertions.Expect(said.First).ToHaveTextAsync("message 1");
        var now = (await said.Nth(5).BoundingBoxAsync())!;
        Assert.InRange(now.Y, was - 2, was + 2);
        await Assertions.Expect(page.GetByText("Loading older messages…")).ToHaveCountAsync(0);

        // Put away and brought back from its own screen, it is in the list again, however far down it stands.
        ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        await Button("Chat menu").ClickAsync();
        await Button("Archive").ClickAsync();
        await Assertions.Expect(listed).ToHaveCountAsync(52);
        await Button("Archived").ClickAsync();
        await Assertions.Expect(listed).ToHaveCountAsync(1);
        await listed.First.ClickAsync();
        await Button("Chat menu").ClickAsync();
        await Button("Unarchive").ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Dialog)).ToHaveCountAsync(0);
        await Button("Back").ClickAsync();
        await Button("Active").ClickAsync();
        await Assertions.Expect(listed).ToHaveCountAsync(50);
        await page.GetByText("Loading older chats…").ScrollIntoViewIfNeededAsync();
        await Assertions.Expect(listed).ToHaveCountAsync(53);
        await listed.Last.ClickAsync();

        // Deleted from far down the list, it leaves the list at once.
        await page.GetByRole(AriaRole.Button, new() { Name = "Chat menu" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Delete chat" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Delete for good" }).ClickAsync();
        await Assertions.Expect(listed).ToHaveCountAsync(52);

        // A space shows its newest few, and all of them on a page of their own.
        await page.EvaluateAsync($"() => {{ location.hash = '/space/{space}'; }}");
        var here = page.GetByRole(AriaRole.Region, new() { Name = "Chats" }).GetByRole(AriaRole.Link);
        await Assertions.Expect(here).ToHaveCountAsync(6);
        await here.Last.ClickAsync();
        var rows = page.Locator(".narrow a.row");
        await Assertions.Expect(rows).ToHaveCountAsync(50);
        await page.GetByText("Loading older chats…").ScrollIntoViewIfNeededAsync();
        await Assertions.Expect(rows).ToHaveCountAsync(52);
        await page.GetByLabel("Search these chats").FillAsync("51");
        await Assertions.Expect(rows).ToHaveCountAsync(1);
        Assert.Empty(refused);
    }

    [Fact]
    public async Task A_chat_is_given_a_model_and_looked_into()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        using var model = new StubOpenRouter(TestPorts.Next(), "Noted.");
        var (_, page, refused, _) = await PairAsync(browser, model);
        var replies = page.Locator(".it");
        var header = page.Locator(".bar.chat");
        var sheet = page.GetByRole(AriaRole.Dialog);
        ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        Task<int> Sideways(string selector) => page.Locator(selector).EvaluateAsync<int>("box => box.scrollWidth - box.clientWidth");
        async Task SendAsync(string said, int reply)
        {
            await page.GetByLabel("Message").FillAsync(said);
            await Button("Send").ClickAsync();
            await Assertions.Expect(replies).ToHaveCountAsync(reply);
        }

        bool Asked(string words, string name, string? effort) => model.Requests.Any(request =>
            request.Body.Contains(words, StringComparison.Ordinal)
            && request.Body.Contains($"\"model\":\"{name}\"", StringComparison.Ordinal)
            && (effort is null || request.Body.Contains($"\"effort\":\"{effort}\"", StringComparison.Ordinal)));

        // The default model is chosen in Settings, and answers the next chat that chose none, with no restart.
        await page.GotoAsync(new Uri(new Uri(page.Url), "/#/settings").ToString());
        await ChooseAsync(page, page.GetByLabel("Default model", new() { Exact = true }), "thinker", search: "openrouter thinker");
        await Assertions.Expect(page.GetByRole(AriaRole.Status)).ToHaveTextAsync("Saved.");
        await Assertions.Expect(page.GetByLabel("Default model", new() { Exact = true })).ToContainTextAsync("thinker");
        Assert.Contains("default: openrouter:vendor/thinker", await File.ReadAllTextAsync(_home.Paths.ConfigFile, Cancellation));
        await page.GotoAsync(new Uri(new Uri(page.Url), "/#/chats").ToString());
        await Button("New chat").ClickAsync();
        await Button("Start chat").ClickAsync();
        await SendAsync("Who answers", 1);
        Assert.True(Asked("Who answers", "vendor/thinker", effort: null), "The new default model did not answer.");
        await page.GotoAsync(new Uri(new Uri(page.Url), "/#/chats").ToString());
        await Button("New chat").ClickAsync();
        await Button("Start chat").ClickAsync();

        // Chosen before the first message, the model answers that one already. One without tools is not offered.
        await Button("Model: Default model").ClickAsync();
        // Each says who serves it, since two may serve a model of one name.
        ILocator Served(string name) => sheet.Locator(".row").Filter(new() { HasText = name }).Filter(new() { HasText = "openrouter" });
        await Assertions.Expect(Served("thinker")).ToHaveCountAsync(1);
        await Assertions.Expect(Served("talker")).ToHaveCountAsync(0);
        await Served("thinker").ClickAsync();
        Assert.Equal(0, await Sideways("dialog"));
        await Button("Done").ClickAsync();
        await SendAsync("First words", 1);
        Assert.True(Asked("First words", "vendor/thinker", effort: null), "The first message did not go to the model chosen.");

        // And a level chosen in the chat goes with the next.
        await Button("Model: thinker").ClickAsync();
        await sheet.GetByRole(AriaRole.Button, new() { Name = "low", Exact = true }).ClickAsync();
        await Button("Done").ClickAsync();
        await Assertions.Expect(Button("Model: thinker · low")).ToBeVisibleAsync();
        await SendAsync("Second words", 2);
        Assert.True(Asked("Second words", "vendor/thinker", "low"), "The level chosen did not go with the message.");
        Assert.Equal(0, await Sideways(".box"));

        // The menu says how full the model's room is, and makes room by summing up the earlier turns, once.
        await Button("Chat menu").ClickAsync();
        await Assertions.Expect(sheet).ToContainTextAsync("of 200k used");
        var room = sheet.Locator(".row").Filter(new() { HasText = "Make room in the context" });
        await room.ClickAsync();
        await Assertions.Expect(sheet.GetByRole(AriaRole.Status)).ToContainTextAsync("Summarized 2 earlier turns: about ");
        await room.ClickAsync();
        await Assertions.Expect(sheet.GetByRole(AriaRole.Status)).ToHaveTextAsync("There is nothing to summarize yet.");
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(sheet).ToHaveCountAsync(0);

        // A skill is offered once a slash is written, and asked for in the terminal's words; the chat shows what was written.
        var skill = Directory.CreateDirectory(Path.Combine(_home.Paths.SkillsDirectory, "tide-table")).FullName;
        await File.WriteAllTextAsync(
            Path.Combine(skill, "SKILL.md"), "---\nname: tide-table\ndescription: The tides of a day\n---\nList them.\n", Cancellation);
        var message = page.GetByLabel("Message");
        await message.FillAsync("/ti");
        await page.GetByRole(AriaRole.Button, new() { Name = "/tide-table The tides of a day" }).ClickAsync();
        await Assertions.Expect(message).ToHaveValueAsync("/tide-table ");
        await message.PressSequentiallyAsync("for Sunday");
        await Button("Send").ClickAsync();
        await Assertions.Expect(page.Locator(".me").Last).ToHaveTextAsync("/tide-table for Sunday");
        await Assertions.Expect(replies).ToHaveCountAsync(3);
        Assert.Contains(model.Requests, request => request.Body.Contains(
            "Use the skill tide-table now: call load_skill with that name first, then follow it. What it is for this time: for Sunday",
            StringComparison.Ordinal));
        await Assertions.Expect(header).ToBeVisibleAsync();
        Assert.Empty(refused);
    }

    [Fact]
    public async Task A_task_is_released_run_renamed_and_removed()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        using var model = new StubOpenRouter(TestPorts.Next(), "Tidied.");
        var (_, page, refused, _) = await PairAsync(browser, model);
        var places = page.GetByRole(AriaRole.Navigation, new() { Name = "Places" });
        var heading = page.GetByRole(AriaRole.Heading, new() { Level = 1 });
        var sheet = page.GetByRole(AriaRole.Dialog);
        var done = page.GetByRole(AriaRole.Status);
        ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        ILocator Part(string name) => page.GetByRole(AriaRole.Region, new() { Name = name });
        Task<int> Sideways() => page.Locator(".scroll").EvaluateAsync<int>("box => box.scrollWidth - box.clientWidth");

        await RunAsync("tasks", "add", "nightly", "--title", "Nightly", "--prompt", "tidy up", "--cron", "0 2 * * *");
        await RunAsync("tasks", "add", "notes", "--title", "Notes", "--prompt", "write the notes");
        await places.GetByRole(AriaRole.Link, new() { Name = "Tasks" }).ClickAsync();
        await Part("Held").GetByRole(AriaRole.Link).Filter(new() { HasText = "nightly" }).ClickAsync();

        // Its page says what it is, and what is done with it says what happened.
        await Assertions.Expect(page.Locator(".facts")).ToContainTextAsync("every day at 02:00");
        await Assertions.Expect(page.Locator(".written")).ToHaveTextAsync("tidy up");
        await Button("Release").ClickAsync();
        await Assertions.Expect(Button("Hold")).ToBeVisibleAsync();
        await Assertions.Expect(done).ToBeVisibleAsync();
        await Button("Run now").ClickAsync();
        // The run shows with its chat, which opens and comes back.
        var run = Part("Runs").GetByRole(AriaRole.Link);
        await Assertions.Expect(run).ToContainTextAsync("completed", new() { Timeout = 30_000 });
        await run.ClickAsync();
        await Assertions.Expect(page.Locator(".it")).ToContainTextAsync("Tidied.");
        await Button("Back").ClickAsync();
        Assert.Equal(0, await Sideways());

        await Button("Rename").ClickAsync();
        await sheet.GetByLabel("Name").FillAsync("notes");
        await sheet.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Assertions.Expect(sheet.GetByRole(AriaRole.Alert)).ToContainTextAsync("taken");
        await sheet.GetByLabel("Name").FillAsync("every-night");
        await sheet.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Assertions.Expect(heading).ToContainTextAsync("every-night");
        await Button("Remove").ClickAsync();
        await Button("Remove it").ClickAsync();
        await Assertions.Expect(page.Locator(".row .t")).ToHaveTextAsync(["notes"]);

        // Every held task is released at once, which one with no time answers by running. A failure is shown as one.
        await page.RouteAsync("**/v1/tasks/release-all", route => route.AbortAsync());
        await Button("Release all held").ClickAsync();
        await sheet.GetByRole(AriaRole.Button, new() { Name = "Release", Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("cannot be reached");
        await page.UnrouteAsync("**/v1/tasks/release-all");
        await Button("Release all held").ClickAsync();
        await sheet.GetByRole(AriaRole.Button, new() { Name = "Release", Exact = true }).ClickAsync();
        await Assertions.Expect(Part("Done")).ToContainTextAsync("notes", new() { Timeout = 30_000 });

        // At a computer's width the list stays beside the open task.
        await page.SetViewportSizeAsync(1280, 800);
        await Part("Done").GetByRole(AriaRole.Link).ClickAsync();
        await Assertions.Expect(page.Locator(".listcol [aria-current=page]")).ToContainTextAsync("notes");
        await Assertions.Expect(page.Locator(".facts")).ToContainTextAsync("Notes");
        Assert.Empty(refused);
    }

    [Fact]
    public async Task A_task_is_made_and_changed_in_its_form()
    {
        SkipWithoutTheApp();
        InstalledExtension.Running(_home.Paths, "echo", "echo");
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        using var model = new StubOpenRouter(TestPorts.Next(), "Done.");
        var (_, page, refused, _) = await PairAsync(browser, model);
        var heading = page.GetByRole(AriaRole.Heading, new() { Level = 1 });
        var facts = page.Locator(".facts");
        ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        ILocator Field(string label) => page.GetByLabel(label, new() { Exact = true });
        Task<int> Sideways() => page.Locator(".scroll").Last.EvaluateAsync<int>("box => box.scrollWidth - box.clientWidth");

        await page.GetByRole(AriaRole.Link, new() { Name = "Tasks" }).ClickAsync();
        await Button("New task").ClickAsync();
        await Field("Name").FillAsync("The Brief");
        await Field("What it is, on one line").FillAsync("Morning brief");
        await Field("What the agent is asked to do").FillAsync("Write what matters today.");
        await Button("Repeats").ClickAsync();
        await ChooseAsync(page, Field("How often"), "Every week");
        await ChooseAsync(page, Field("On"), "Friday");
        await Field("At").FillAsync("07:30");
        // Found by the name the zone has now, whatever the browser calls it.
        await ChooseAsync(page, Field("Time zone"), "Asia/Kolkata", search: "kolkata");
        Assert.Equal(0, await Sideways());

        // What the service refuses is said, with what was typed kept.
        await Button("Save").ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("lowercase letters");
        await Field("Name").FillAsync("brief");
        await Button("Save").ClickAsync();
        await Assertions.Expect(heading).ToContainTextAsync("brief");
        await Assertions.Expect(facts).ToContainTextAsync("every Friday at 07:30");
        await Assertions.Expect(facts).ToContainTextAsync("Asia/Kolkata");
        Assert.Equal(0, await Sideways());

        // Changed to run once, the schedule it had is taken out of its file.
        await Button("Edit").ClickAsync();
        await Assertions.Expect(Field("On")).ToContainTextAsync("Friday");
        await Button("Once").ClickAsync();
        await Field("Date and time").FillAsync("2099-01-02T09:00");
        await Field("Most a run may spend, in dollars").FillAsync("0.5");
        await Button("Save").ClickAsync();
        await Assertions.Expect(facts).ToContainTextAsync("once at 2099-01-02 09:00");
        await Assertions.Expect(facts).ToContainTextAsync("$0.5");
        var file = await File.ReadAllTextAsync(Path.Combine(_home.Paths.TasksDirectoryOf(null), "brief.md"), Cancellation);
        Assert.DoesNotContain("cron:", file);
        Assert.Contains("2099-01-02T09:00", file);
        Assert.Empty(refused);

        // One done by a runner takes the passkey, which the form asks for and then saves.
        var confirmations = 0;
        page.Request += (_, request) => confirmations += request.Url.EndsWith("/auth/confirm", StringComparison.Ordinal) ? 1 : 0;
        await Button("Back").ClickAsync();
        await Button("New task").ClickAsync();
        await Field("Name").FillAsync("tidy");
        await Field("What it is, on one line").FillAsync("Tidy the folder");
        await Field("What the agent is asked to do").FillAsync("Tidy it.");
        await ChooseAsync(page, Field("Done by"), "Echo");
        await Field("Folder, as a full path on the server").FillAsync(Directory.CreateDirectory(Path.Combine(_home.Paths.Home, "project")).FullName);
        await Button("Save").ClickAsync();
        await Assertions.Expect(heading).ToContainTextAsync("tidy");
        Assert.Equal(1, confirmations);
    }

    [Fact]
    public async Task A_suggestion_is_approved_and_undone_and_another_rejected()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        using var model = new StubOpenRouter(TestPorts.Next(), "Noted.", said =>
            said.Contains("miles", StringComparison.Ordinal)
                ? ("suggest", """{"kind":"memory","action":"add","target":"user","subject":"You prefer metric units","reason":"You corrected a reply that used miles.","text":"Use metric units."}""")
            : said.Contains("shorter", StringComparison.Ordinal)
                ? ("suggest", """{"kind":"memory","action":"add","target":"user","subject":"You like short replies","reason":"You asked for less.","text":"Keep replies short.","new":true}""")
            : null);
        var (_, page, refused, _) = await PairAsync(browser, model);
        ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        ILocator Row(string name) => page.Locator(".row").Filter(new() { HasText = name });
        var head = page.Locator(".pane header .title");
        var diff = page.Locator(".diff");
        var said = page.GetByRole(AriaRole.Status);

        await page.GetByRole(AriaRole.Link, new() { Name = "Chats" }).ClickAsync();
        await Button("New chat").ClickAsync();
        await Button("Start chat").ClickAsync();
        foreach (var (words, replies) in new[] { ("Not miles", 1), ("Make it shorter", 2) })
        {
            await page.GetByLabel("Message").FillAsync(words);
            await Button("Send").ClickAsync();
            await Assertions.Expect(page.Locator(".it").Filter(new() { HasText = "Noted." })).ToHaveCountAsync(replies);
        }

        await Button("Back").ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Today" }).ClickAsync();
        await Assertions.Expect(Row("2 changes are suggested")).ToBeVisibleAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "More" }).ClickAsync();
        await Assertions.Expect(Row("Suggestions")).ToContainTextAsync("2 waiting");
        await Row("Suggestions").ClickAsync();
        await Row("You prefer metric units").ClickAsync();
        await Assertions.Expect(diff).ToContainTextAsync("Use metric units.");
        // The chat it came from, by its title.
        await Assertions.Expect(page.Locator(".card a")).ToHaveAttributeAsync("href", new Regex("^#/chat/"));

        // What was approved is what was shown: a file written since is shown first.
        await File.WriteAllTextAsync(_home.Paths.UserFile, "- Written by hand.\n", Cancellation);
        await Button("Approve").ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("It had changed since you saw it.");
        await Assertions.Expect(diff).ToContainTextAsync("Written by hand.");
        Assert.DoesNotContain("metric", await File.ReadAllTextAsync(_home.Paths.UserFile, Cancellation));

        await Button("Edit").ClickAsync();
        await page.GetByLabel("Text to write").FillAsync("Use metric units, always.");
        await Button("Save and approve").ClickAsync();
        await Assertions.Expect(said).ToBeVisibleAsync();
        Assert.Contains("Use metric units, always.", await File.ReadAllTextAsync(_home.Paths.UserFile, Cancellation));

        await page.GetByRole(AriaRole.Link, new() { Name = "See changes, and undo" }).ClickAsync();
        await Button("Knowledge").ClickAsync();
        await Assertions.Expect(page.GetByText("No changes of this kind yet.")).ToBeVisibleAsync();
        await Button("Memory").ClickAsync();
        await page.Locator(".pane a.row").ClickAsync();
        await Assertions.Expect(diff).ToContainTextAsync("Use metric units, always.");

        // What the change wrote is gone, so there is nothing to take back, which is said.
        var written = await File.ReadAllTextAsync(_home.Paths.UserFile, Cancellation);
        await File.WriteAllTextAsync(_home.Paths.UserFile, "- Written by hand.\n", Cancellation);
        await Button("Undo this change").ClickAsync();
        await Button("Undo").ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("cannot be undone");

        await File.WriteAllTextAsync(_home.Paths.UserFile, written, Cancellation);
        await Button("Undo this change").ClickAsync();
        await Button("Undo").ClickAsync();
        await Assertions.Expect(said).ToContainTextAsync("Undid the change");
        await Assertions.Expect(Button("Undo this change")).ToHaveCountAsync(0);
        var left = await File.ReadAllTextAsync(_home.Paths.UserFile, Cancellation);
        Assert.DoesNotContain("metric", left);
        Assert.Contains("Written by hand.", left);
        await Button("Back").ClickAsync();
        await Assertions.Expect(Row("undone")).ToHaveCountAsync(1);

        // The other is turned down from the list, where it was held.
        await page.EvaluateAsync("() => { location.hash = '/suggestions'; }");
        await Row("You like short replies").ClickAsync(new() { Button = MouseButton.Right });
        await page.GetByRole(AriaRole.Dialog, new() { Name = "Suggestion", Exact = true }).GetByRole(AriaRole.Button, new() { Name = "Reject" }).ClickAsync();
        await page.GetByLabel("Why (optional)").FillAsync("Not so");
        await Button("Reject it").ClickAsync();
        await Assertions.Expect(page.GetByText("Nothing is waiting.")).ToBeVisibleAsync();
        await Button("Rejected").ClickAsync();
        await Row("You like short replies").ClickAsync();
        await Assertions.Expect(page.GetByText("You rejected this, and said: Not so")).ToBeVisibleAsync();

        await Button("Back").ClickAsync();
        await Button("Set up the weekly review").ClickAsync();
        await Assertions.Expect(Row("learning-review")).ToContainTextAsync("not released");

        await page.SetViewportSizeAsync(1280, 800);
        await page.EvaluateAsync("() => { location.hash = '/more'; }");
        await Assertions.Expect(head).ToHaveTextAsync("Suggestions");
        await Assertions.Expect(page.GetByRole(AriaRole.Link, new() { Name = "This computer" })).ToBeVisibleAsync();
        Assert.Empty(refused);
    }

    [Fact]
    public async Task A_space_is_made_used_in_a_chat_renamed_and_removed()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        using var model = new StubOpenRouter(TestPorts.Next(), "Noted.");
        var (_, page, refused, _) = await PairAsync(browser, model);
        ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        ILocator Row(string name) => page.Locator(".row").Filter(new() { HasText = name });
        var head = page.Locator(".pane header .title");
        var sub = page.Locator(".pane header .sub");
        var said = page.GetByRole(AriaRole.Status);
        var chats = page.GetByRole(AriaRole.Region, new() { Name = "Chats" }).Locator("a.row");

        await page.GetByRole(AriaRole.Link, new() { Name = "Spaces" }).ClickAsync();
        await Button("New space").ClickAsync();
        await page.GetByLabel("Name").FillAsync("work");
        await page.GetByLabel("Description").FillAsync("Job search.");
        await Button("Make the space").ClickAsync();
        await Assertions.Expect(head).ToHaveTextAsync("work");
        await Assertions.Expect(said).ToContainTextAsync("Created the space work");

        await Button("Settings").ClickAsync();
        await page.GetByLabel("Instructions").FillAsync("Answer in one line, for the job search.");
        await Button("Save").ClickAsync();
        await Assertions.Expect(said).ToContainTextAsync("Changed the space work");

        await Button("Back").ClickAsync();
        await Button("New chat here").ClickAsync();
        await page.GetByLabel("Message").FillAsync("Hello");
        await Button("Send").ClickAsync();
        await Assertions.Expect(page.Locator(".it")).ToContainTextAsync(["Noted."]);
        Assert.Contains(model.Requests, request => request.Body.Contains("for the job search", StringComparison.Ordinal));
        await Button("Back").ClickAsync();
        await Assertions.Expect(chats).ToHaveCountAsync(1);

        await Row("Changes").ClickAsync();
        await Assertions.Expect(sub).ToHaveTextAsync("in work");
        await Assertions.Expect(page.Locator(".pane a.row")).ToContainTextAsync(["Changed the space work", "Created the space work"]);
        await Button("Back").ClickAsync();
        await Row("Suggestions").ClickAsync();
        await Assertions.Expect(sub).ToHaveTextAsync("in work");
        await Button("Back").ClickAsync();

        // What is added from a space's screen is the space's, unless that is changed.
        foreach (var add in new[] { "Add a tool", "Add an MCP server" })
        {
            await Row("Skills").ClickAsync();
            await Assertions.Expect(sub).ToHaveTextAsync("in work");
            await Button(add).ClickAsync();
            await Assertions.Expect(page.Locator("#where")).ToContainTextAsync("work");
            await page.GoBackAsync();
            await page.GoBackAsync();
        }

        await Button("Settings").ClickAsync();
        await page.GetByLabel("Folder on the server").FillAsync("nowhere");
        await Button("Save").ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("The working folder must be the full path");

        await Button("Rename").ClickAsync();
        await page.GetByLabel("New name").FillAsync("job");
        await Button("Save the name").ClickAsync();
        await Assertions.Expect(head).ToHaveTextAsync("job");

        await Button("Remove").ClickAsync();
        await Button("Remove it").ClickAsync();
        await Assertions.Expect(page.GetByText("No spaces yet.")).ToBeVisibleAsync();
        var spaces = page.GetByRole(AriaRole.Navigation, new() { Name = "Places" }).GetByRole(AriaRole.Link, new() { Name = "Spaces" });
        await Assertions.Expect(spaces).ToHaveAttributeAsync("aria-current", "page");
        Assert.False(Directory.Exists(Path.Combine(_home.Paths.SpacesDirectory, "job")));

        await page.SetViewportSizeAsync(1280, 800);
        await page.EvaluateAsync("() => { location.hash = '/spaces'; }");
        await Assertions.Expect(spaces).ToHaveAttributeAsync("aria-current", "page");
        Assert.Empty(refused);
    }

    [Fact]
    public async Task An_agent_is_made_chatted_with_changed_and_removed()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        using var model = new StubOpenRouter(TestPorts.Next(), "Noted.");
        var (_, page, refused, _) = await PairAsync(browser, model);
        ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        ILocator Row(string name) => page.Locator(".row").Filter(new() { HasText = name });
        var head = page.Locator(".pane header .title");
        var said = page.GetByRole(AriaRole.Status);
        var file = Path.Combine(_home.Paths.AgentsDirectory, "scout", "AGENT.md");

        await page.GetByRole(AriaRole.Link, new() { Name = "More" }).ClickAsync();
        await Row("who does the work").ClickAsync();
        await Button("New agent").ClickAsync();
        await page.GetByLabel("Name").FillAsync("scout");
        await page.GetByLabel("Description").FillAsync("Looks things up.");
        await page.GetByLabel("Instructions").FillAsync("Always say where a fact came from.");
        await Button("Make the agent").ClickAsync();
        await Assertions.Expect(head).ToHaveTextAsync("scout");
        // What the new agent may do is said where it can be seen.
        await Assertions.Expect(said).ToContainTextAsync("It has every tool");

        // A list of none is not the same as leaving it out.
        await ChooseAsync(page, page.GetByLabel("Tools", new() { Exact = true }), "Only these");
        await Button("Save").ClickAsync();
        await Assertions.Expect(said).ToContainTextAsync("Changed the agent scout");
        Assert.Contains("tools: []", await File.ReadAllTextAsync(file, Cancellation));
        await ChooseAsync(page, page.GetByLabel("Tools", new() { Exact = true }), "All of them");
        await Button("Save").ClickAsync();
        await Assertions.Expect(said).ToContainTextAsync("It has every tool");
        Assert.DoesNotContain("tools:", await File.ReadAllTextAsync(file, Cancellation));

        await page.GotoAsync(new Uri(new Uri(page.Url), "/#/chats").ToString());
        await Button("New chat").ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "scout" }).ClickAsync();
        await Button("Start chat").ClickAsync();
        await page.GetByLabel("Message").FillAsync("Hello");
        await Button("Send").ClickAsync();
        await Assertions.Expect(page.Locator(".it")).ToContainTextAsync(["Noted."]);
        Assert.Contains(model.Requests, request => request.Body.Contains("where a fact came from", StringComparison.Ordinal));

        await page.GotoAsync(new Uri(new Uri(page.Url), "/#/agents").ToString());
        await Row("scout").ClickAsync();
        await Button("Remove").ClickAsync();
        await Button("Remove it").ClickAsync();
        await Assertions.Expect(head).ToHaveTextAsync("Agents");
        await Assertions.Expect(Row("scout")).ToHaveCountAsync(0);
        Assert.False(File.Exists(file));

        // The lead agent cannot be renamed or removed.
        await Row("Enkidu").ClickAsync();
        await Assertions.Expect(Button("Save")).ToBeVisibleAsync();
        await Assertions.Expect(Button("Remove")).ToHaveCountAsync(0);
        Assert.Empty(refused);
    }

    [Fact]
    public async Task A_tool_and_an_MCP_server_are_set_up_in_the_app_and_used_in_a_chat()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        // A script that says the tool ran, in what this machine can run.
        var (program, script) = OperatingSystem.IsWindows() ? ("powershell", "run.ps1") : ("sh", "run.sh");
        var arguments = OperatingSystem.IsWindows() ? "-NoProfile\n-File\nrun.ps1" : "run.sh";
        using var model = new StubOpenRouter(
            TestPorts.Next(),
            "Done.",
            said => said.Contains("greet", StringComparison.Ordinal) ? ("greeter", """{"who":"you"}""")
                : said.Contains("echo", StringComparison.Ordinal) ? ("use_server", """{"name":"stub"}""")
                : null,
            after: result => result.Contains("stub__echo: Says", StringComparison.Ordinal) ? ("stub__echo", """{"text":"echoed back"}""") : null);
        var (_, page, refused, _) = await PairAsync(browser, model);
        ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        ILocator Box(string name) => page.GetByRole(AriaRole.Textbox, new() { Name = name, Exact = true });
        ILocator Row(string name) => page.Locator(".row").Filter(new() { HasText = name });
        var said = page.GetByRole(AriaRole.Status);
        var approval = page.GetByRole(AriaRole.Region, new() { Name = "Approval" });
        async Task OpenList()
        {
            await page.GotoAsync(new Uri(new Uri(page.Url), "/#/skills").ToString());
        }

        await OpenList();
        await Button("Add a tool").ClickAsync();
        await Box("Name").FillAsync("greeter");
        await Box("What it does").FillAsync("Greets someone.");
        await Box("Program").FillAsync(program);
        await Box("Its arguments").FillAsync(arguments);
        await Box($"Script, {script}").FillAsync("echo \"greeted by the script\"\n");
        await Button("Add an argument").ClickAsync();
        await Box("Name of the argument").FillAsync("who");
        await Button("Save").ClickAsync();
        await Assertions.Expect(said).ToContainTextAsync("Saved. Its first use asks you.");
        await Assertions.Expect(page.GetByText("Not approved yet")).ToBeVisibleAsync();

        await OpenList();
        await Button("Add an MCP server").ClickAsync();
        await Box("Name").FillAsync("stub");
        await Box("Program").FillAsync(StubMcp.Program);
        await Button("Save").ClickAsync();
        await Assertions.Expect(said).ToContainTextAsync("Saved.");
        await Button("Try it").ClickAsync();
        await Assertions.Expect(said).ToContainTextAsync("Its tools: ");
        await Assertions.Expect(said).ToContainTextAsync("echo");

        // What was written is read back, and a change to it is offered to be saved.
        await OpenList();
        await Row("greeter").ClickAsync();
        await Assertions.Expect(Box($"Script, {script}")).ToHaveValueAsync("echo \"greeted by the script\"\n");
        await Assertions.Expect(Box("Name of the argument")).ToHaveValueAsync("who");
        await Assertions.Expect(Button("Save")).ToHaveCountAsync(0);

        // One Enkidu wrote among its files is read and installed.
        var draft = Directory.CreateDirectory(Path.Combine(_home.Paths.FilesDirectory, "chat", "notify")).FullName;
        await File.WriteAllTextAsync(
            Path.Combine(draft, "TOOL.md"),
            $"---\nname: notify\ndescription: Sends a note.\ncommand: [sh, send.sh]\nparameters: {{\"type\":\"object\"}}\nsecrets: [NOTE_KEY]\n---\n",
            Cancellation);
        await File.WriteAllTextAsync(Path.Combine(draft, "send.sh"), "echo sent\n", Cancellation);
        await OpenList();
        await page.GetByRole(AriaRole.Region, new() { Name = "Written by Enkidu, not installed" }).GetByRole(AriaRole.Link).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Group).Filter(new() { Has = page.Locator("summary", new() { HasTextString = "send.sh" }) })).ToContainTextAsync("echo sent");
        await page.GetByLabel("Secret NOTE_KEY").FillAsync("a-note-key");
        await Button("Install").ClickAsync();
        await Assertions.Expect(said).ToContainTextAsync("Installed.");
        await Assertions.Expect(page.GetByLabel("Secret NOTE_KEY")).ToHaveValueAsync("");
        Assert.True(File.Exists(Path.Combine(_home.Paths.ToolsDirectory, "notify", "send.sh")));
        Assert.Contains("NOTE_KEY=a-note-key", await File.ReadAllTextAsync(_home.Paths.SecretsFile, Cancellation));

        // A newer one of an installed tool's name is that tool's update, and is installed from the tool.
        await File.WriteAllTextAsync(Path.Combine(draft, "send.sh"), "echo sent again\n", Cancellation);
        await OpenList();
        await Assertions.Expect(page.GetByRole(AriaRole.Region, new() { Name = "Written by Enkidu, not installed" })).ToHaveCountAsync(0);
        await Row("notify").ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "See what changes" }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Group).Filter(new() { Has = page.Locator("summary", new() { HasTextString = "send.sh" }) })).ToContainTextAsync("+ echo sent again");
        await Button("Update").ClickAsync();
        await Assertions.Expect(said).ToContainTextAsync("Updated. Its first use asks you.");
        Assert.Equal("echo sent again\n", await File.ReadAllTextAsync(Path.Combine(_home.Paths.ToolsDirectory, "notify", "send.sh"), Cancellation));

        await page.GotoAsync(new Uri(new Uri(page.Url), "/#/chats").ToString());
        await Button("New chat").ClickAsync();
        await Button("Start chat").ClickAsync();
        var message = page.GetByLabel("Message");
        await message.FillAsync("Please greet me");
        await Button("Send").ClickAsync();
        await Assertions.Expect(approval).ToContainTextAsync("greeter");
        await approval.GetByRole(AriaRole.Button, new() { Name = "Yes", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator(".it")).ToContainTextAsync(["Done."]);
        Assert.Contains(model.Requests, request => request.Body.Contains("greeted by the script", StringComparison.Ordinal));

        await message.FillAsync("Now echo something");
        await Button("Send").ClickAsync();
        await Assertions.Expect(approval).ToContainTextAsync("stub");
        await approval.GetByRole(AriaRole.Button, new() { Name = "Yes", Exact = true }).ClickAsync();
        // The server's own tool asks as well.
        await Assertions.Expect(approval).ToContainTextAsync("echoed back");
        await approval.GetByRole(AriaRole.Button, new() { Name = "Yes", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator(".it")).ToContainTextAsync(["Done.", "Done."]);
        Assert.Contains(model.Requests, request => request.Body.Contains("echoed back", StringComparison.Ordinal));

        await OpenList();
        // What is installed as it was written is no longer offered.
        await Assertions.Expect(Row("notify")).ToHaveCountAsync(1);
        await Row("stub").ClickAsync();
        await Button("Remove").ClickAsync();
        await Button("Remove it").ClickAsync();
        await Assertions.Expect(said).ToContainTextAsync("stub was removed.");
        await Assertions.Expect(page.GetByRole(AriaRole.Region, new() { Name = "MCP servers" })).ToContainTextAsync("No MCP servers connected.");

        // A removed tool takes the folder it was written in, and one never installed is removed from its own screen.
        var written = page.GetByRole(AriaRole.Region, new() { Name = "Written by Enkidu, not installed" });
        await Row("notify").ClickAsync();
        await Button("Remove").ClickAsync();
        await Button("Remove it").ClickAsync();
        await Assertions.Expect(said).ToContainTextAsync("notify was removed.");
        await Assertions.Expect(written).ToHaveCountAsync(0);
        Assert.False(Directory.Exists(draft));

        var other = Directory.CreateDirectory(Path.Combine(_home.Paths.FilesDirectory, "chat", "other")).FullName;
        await File.WriteAllTextAsync(
            Path.Combine(other, "TOOL.md"), "---\nname: other\ndescription: Another.\ncommand: [sh, run.sh]\n---\n", Cancellation);
        await page.ReloadAsync();
        await written.GetByRole(AriaRole.Link).ClickAsync();
        await Button("Remove").ClickAsync();
        await Button("Remove it").ClickAsync();
        await Assertions.Expect(said).ToContainTextAsync("other was removed.");
        await Assertions.Expect(written).ToHaveCountAsync(0);
        Assert.False(Directory.Exists(other));
        Assert.Empty(refused);
    }

    [Fact]
    public async Task A_picture_is_asked_for_with_the_plus_button_and_shows_with_what_it_cost()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        using var model = new StubOpenRouter(
            TestPorts.Next(),
            "Here it is.",
            said => said.Contains("cedar", StringComparison.Ordinal) ? ("create_image", """{"description":"A cedar forest","name":"cedar"}""") : null);
        var (_, page, refused, _) = await PairAsync(browser, model);
        await page.GetByRole(AriaRole.Link, new() { Name = "Chats" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "New chat" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Start chat" }).ClickAsync();

        await page.GetByRole(AriaRole.Button, new() { Name = "Add a file or a skill" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Create an image" }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Button, new() { Name = "Vendor: Painter" })).ToContainTextAsync("$0.04 an image");
        await page.GetByRole(AriaRole.Button, new() { Name = "Vendor: Painter" }).ClickAsync();
        await page.GetByLabel("Message").FillAsync("A cedar forest at dawn");
        await page.GetByRole(AriaRole.Button, new() { Name = "Send" }).ClickAsync();

        var card = page.Locator(".file").Filter(new() { HasText = "cedar.png" });
        await Assertions.Expect(card).ToContainTextAsync("$0.04");
        await Assertions.Expect(card.GetByRole(AriaRole.Img, new() { Name = "cedar.png" })).ToBeVisibleAsync();
        Assert.Contains(model.Requests, request => request.Body.Contains("\"model\":\"vendor/painter\"", StringComparison.Ordinal));
        Assert.Empty(refused);
    }

    [Fact]
    public async Task What_is_said_into_the_microphone_lands_in_the_box_tidied_and_is_not_sent()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        using var model = new StubOpenRouter(TestPorts.Next(), "Remind me to water the plants.");
        var (_, page, refused, _) = await PairAsync(browser, model);
        await page.GetByRole(AriaRole.Link, new() { Name = "Chats" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "New chat" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Start chat" }).ClickAsync();

        await page.GetByRole(AriaRole.Button, new() { Name = "Speak" }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Timer)).ToHaveTextAsync("0:01");
        var off = await page.GetByRole(AriaRole.Timer).EvaluateAsync<double>(
            "timer => { const t = timer.getBoundingClientRect(), f = timer.closest('.field').getBoundingClientRect(); return Math.abs((t.left + t.right - f.left - f.right) / 2); }");
        Assert.True(off < 2, $"The timer is {off} px from the middle.");
        await page.GetByRole(AriaRole.Button, new() { Name = "Finish recording" }).ClickAsync();

        await Assertions.Expect(page.GetByLabel("Message")).ToHaveValueAsync("Remind me to water the plants.");
        await Assertions.Expect(page.Locator(".me")).ToHaveCountAsync(0);
        Assert.Contains(model.Requests, request => request.Body.Contains("\"format\":\"webm\"", StringComparison.Ordinal));
        Assert.Contains(model.Requests, request => request.Body.Contains(StubOpenRouter.Heard, StringComparison.Ordinal));
        Assert.Empty(refused);
    }

    [Fact]
    public async Task A_computer_with_no_passkey_is_added_and_signs_in_with_a_passphrase()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        const string Words = "correct horse battery";
        var (_, _, refused, webPort) = await PairAsync(browser);

        // A computer's browser, with no authenticator of any kind.
        async Task<IPage> ComputerAsync()
        {
            var context = await browser.NewContextAsync(new() { ViewportSize = new() { Width = 1280, Height = 900 } });
            var opened = await context.NewPageAsync();
            opened.PageError += (_, error) => refused.Add(error);
            await opened.GotoAsync($"http://localhost:{webPort}/");
            return opened;
        }

        var page = await ComputerAsync();
        ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        var box = page.GetByLabel("Passphrase", new() { Exact = true });
        var clear = page.GetByRole(AriaRole.Heading, new() { Name = "All clear" });

        await Button("Set a passphrase instead").ClickAsync();
        var code = (await RunAsync("web", "pair")).Split('\n').Single(line => line.StartsWith("    ", StringComparison.Ordinal)).Trim();
        await page.GetByLabel("Pairing code").FillAsync(code);
        await page.GetByLabel("Name this computer").FillAsync("Work laptop");
        await box.FillAsync(Words);
        await page.GetByLabel("The passphrase again").FillAsync("correct horse stapler");
        await Button("Add with this passphrase").ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Alert)).ToHaveTextAsync("The two passphrases are not the same.");
        await page.GetByLabel("The passphrase again").FillAsync(Words);
        await Button("Add with this passphrase").ClickAsync();
        await Assertions.Expect(clear).ToBeVisibleAsync();

        // What takes the passkey on a phone takes the passphrase here.
        await page.GotoAsync($"http://localhost:{webPort}/#/permissions");
        var never = page.GetByRole(AriaRole.Group, new() { Name = "Open a web page" }).GetByRole(AriaRole.Button, new() { Name = "Never" });
        await never.ClickAsync();
        var asked = page.GetByRole(AriaRole.Dialog, new() { Name = "Confirm it is you" });
        await asked.GetByLabel("Your passphrase for this computer").FillAsync("not my passphrase");
        await asked.GetByRole(AriaRole.Button, new() { Name = "Confirm" }).ClickAsync();
        await Assertions.Expect(asked.GetByRole(AriaRole.Alert)).ToHaveTextAsync("That is not the passphrase of this computer.");
        await Assertions.Expect(never).ToHaveAttributeAsync("aria-pressed", "false");
        await asked.GetByLabel("Your passphrase for this computer").FillAsync(Words);
        await asked.GetByRole(AriaRole.Button, new() { Name = "Confirm" }).ClickAsync();
        await Assertions.Expect(never).ToHaveAttributeAsync("aria-pressed", "true");
        await Assertions.Expect(asked).ToHaveCountAsync(0);

        await page.GotoAsync($"http://localhost:{webPort}/#/phone");
        await Button("Sign out").ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Work laptop" })).ToBeVisibleAsync();
        await box.FillAsync(Words);
        await Button("Sign in").ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Navigation, new() { Name = "Places" })).ToBeVisibleAsync();

        // A browser that was not added is offered no passphrase to try.
        page = await ComputerAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Add this computer" })).ToBeVisibleAsync();
        await Button("Already added? Sign in").ClickAsync();
        await Assertions.Expect(Button("Sign in with passkey")).ToBeVisibleAsync();
        await Assertions.Expect(box).ToHaveCountAsync(0);
        Assert.Empty(refused);
    }

    [Fact]
    public async Task Skills_and_tools_are_listed_for_the_chat_they_are_opened_from()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        using var model = new StubOpenRouter(TestPorts.Next(), "Noted.");
        var (_, page, refused, _) = await PairAsync(browser, model);
        ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        ILocator Group(string name) => page.GetByRole(AriaRole.Region, new() { Name = name });
        void Write(string folder, string file, string text)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, file), text);
        }

        Write(Path.Combine(_home.Paths.SkillsDirectoryOf(null), "standup"), "SKILL.md", "---\nname: standup\ndescription: Says what was done.\n---\nList it.");
        Write(Path.Combine(_home.Paths.SkillsDirectoryOf("work"), "oncall"), "SKILL.md", "---\nname: oncall\ndescription: Takes a page.\n---\nTake it.");
        Write(Path.Combine(_home.Paths.SpacesDirectory, "work"), "SPACE.md", "---\nname: work\ndescription: Job search.\n---\n");

        await page.GetByRole(AriaRole.Link, new() { Name = "More" }).ClickAsync();
        await page.Locator(".row").Filter(new() { HasText = "Skills and tools" }).ClickAsync();
        await Assertions.Expect(Group("Skills")).ToContainTextAsync("Says what was done.");
        // A space's own are listed where its chats are.
        await Assertions.Expect(Group("Skills")).Not.ToContainTextAsync("/oncall");
        await Assertions.Expect(Group("Your tools")).ToContainTextAsync("No tools of your own.");
        await Assertions.Expect(Group("MCP servers")).ToContainTextAsync("No MCP servers connected.");

        await page.GotoAsync(new Uri(new Uri(page.Url), "/#/spaces").ToString());
        await page.Locator(".row").Filter(new() { HasText = "Job search." }).ClickAsync();
        await Button("New chat here").ClickAsync();
        await page.GetByLabel("Message").FillAsync("Hello");
        await Button("Send").ClickAsync();
        await Assertions.Expect(page.Locator(".it")).ToContainTextAsync(["Noted."]);

        await Button("Chat menu").ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Skills and tools" }).ClickAsync();
        await Assertions.Expect(page.Locator(".pane header .sub")).ToHaveTextAsync("what this chat can use");
        await Assertions.Expect(Group("Skills")).ToContainTextAsync("/oncall");
        await Assertions.Expect(Group("Skills")).ToContainTextAsync("/standup");
        await Button("Back").ClickAsync();
        await Assertions.Expect(page.Locator(".it")).ToContainTextAsync(["Noted."]);
        Assert.Empty(refused);
    }

    [Fact]
    public async Task A_document_is_written_changed_moved_and_retired_and_the_librarian_set_up()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        using var model = new StubOpenRouter(TestPorts.Next(), "Noted.");
        var (_, page, refused, _) = await PairAsync(browser, model);
        ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        ILocator Row(string name) => page.Locator(".row").Filter(new() { HasText = name });
        var head = page.Locator(".pane header .title");
        var said = page.GetByRole(AriaRole.Status);
        var folder = _home.Paths.KnowledgeDirectoryOf(null);

        await page.GetByRole(AriaRole.Link, new() { Name = "More" }).ClickAsync();
        await Row("Knowledge").ClickAsync();
        await Button("New document").ClickAsync();
        await page.GetByLabel("Path").FillAsync("server/notes.md");
        await page.GetByLabel("What it holds and when it matters").FillAsync("How the server is set up.");
        await page.GetByLabel("Text").FillAsync("## Disk\n\nThe journal is kept under 200 MB.");
        await Button("Save").ClickAsync();
        await Assertions.Expect(head).ToHaveTextAsync("server/notes.md");
        await Assertions.Expect(said).ToContainTextAsync("Added the document server/notes");
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Disk" })).ToBeVisibleAsync();

        await Button("Edit").ClickAsync();
        await page.GetByLabel("Text").FillAsync("The journal is kept under 100 MB.");
        await Button("Save").ClickAsync();
        await Assertions.Expect(said).ToContainTextAsync("Changed the document server/notes");
        await Button("Back").ClickAsync();
        await Assertions.Expect(page.Locator(".prose")).ToContainTextAsync("under 100 MB");

        await Button("Move").ClickAsync();
        await page.GetByLabel("New path").FillAsync("server/disk");
        await Button("Move it").ClickAsync();
        await Assertions.Expect(head).ToHaveTextAsync("server/disk.md");
        Assert.True(File.Exists(Path.Combine(folder, "server", "disk.md")));

        await Button("Retire").ClickAsync();
        await Button("Retire it").ClickAsync();
        await Assertions.Expect(page.GetByText("No documents yet.")).ToBeVisibleAsync();
        await Assertions.Expect(said).ToContainTextAsync("Retired the document server/disk");
        Assert.False(File.Exists(Path.Combine(folder, "server", "disk.md")));

        await Button("Set up the librarian").ClickAsync();
        await Assertions.Expect(Row("knowledge-librarian")).ToContainTextAsync("not released");

        // A part that is two dots would be taken by the browser for another address.
        await Button("New document").ClickAsync();
        await page.GetByLabel("Path").FillAsync("../spaces/x");
        await page.GetByLabel("What it holds and when it matters").FillAsync("No.");
        await page.GetByLabel("Text").FillAsync("No.");
        await Button("Save").ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("A path is folders and a document");
        Assert.False(Directory.Exists(Path.Combine(_home.Paths.SpacesDirectory, "x")));
        Assert.Empty(refused);
    }

    [Fact]
    public async Task A_file_is_opened_described_renamed_and_removed()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        using var model = new StubOpenRouter(TestPorts.Next(), "Noted.");
        var (_, page, refused, _) = await PairAsync(browser, model);
        ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        ILocator Row(string name) => page.Locator(".row").Filter(new() { HasText = name });
        var head = page.Locator(".pane header .title");
        var files = _home.Paths.FilesDirectoryOf(null);
        Directory.CreateDirectory(files);
        await File.WriteAllTextAsync(Path.Combine(files, "report.csv"), "a,b\n1,2\n", Cancellation);

        await page.GetByRole(AriaRole.Link, new() { Name = "More" }).ClickAsync();
        await Row("Files").ClickAsync();
        await Row("report.csv").ClickAsync();
        await Assertions.Expect(head).ToHaveTextAsync("report.csv");
        var download = await page.RunAndWaitForDownloadAsync(() => page.GetByRole(AriaRole.Link, new() { Name = "Save" }).ClickAsync());
        Assert.Equal("report.csv", download.SuggestedFilename);

        await Button("Describe").ClickAsync();
        await page.GetByLabel("What it holds").FillAsync("The figures.");
        await Button("Save").ClickAsync();
        await Assertions.Expect(page.Locator(".facts")).ToContainTextAsync("The figures.");

        await Button("Rename or move").ClickAsync();
        await page.GetByLabel("New path").FillAsync("../out.csv");
        await Button("Move it").ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("is not a name a file can have");
        await page.GetByLabel("New path").FillAsync("2026/figures.csv");
        await Button("Move it").ClickAsync();
        await Assertions.Expect(head).ToHaveTextAsync("figures.csv");
        Assert.True(File.Exists(Path.Combine(files, "2026", "figures.csv")));

        await Button("Remove").ClickAsync();
        await Button("Remove it").ClickAsync();
        await Assertions.Expect(page.Locator(".pane header .sub")).ToHaveTextAsync("removed");
        Assert.False(File.Exists(Path.Combine(files, "2026", "figures.csv")));
        await Button("Back").ClickAsync();
        await Assertions.Expect(page.GetByText("No files here.")).ToBeVisibleAsync();
        await Button("Removed").ClickAsync();
        await Assertions.Expect(page.Locator(".pane a.row")).ToContainTextAsync(["figures"]);
        Assert.Empty(refused);
    }

    [Fact]
    public async Task A_provider_key_is_stored_and_removed_after_the_passkey()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        using var model = new StubOpenRouter(TestPorts.Next(), "Noted.");
        var (_, page, refused, _) = await PairAsync(browser, model);
        ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        ILocator Row(string name) => page.Locator(".row").Filter(new() { HasText = name });
        var confirmations = 0;
        page.Request += (_, request) => confirmations += request.Url.EndsWith("/auth/confirm", StringComparison.Ordinal) ? 1 : 0;
        var status = page.GetByRole(AriaRole.Status);
        var secrets = _home.Paths.SecretsFile;

        await page.GetByRole(AriaRole.Link, new() { Name = "More" }).ClickAsync();
        await Row("Models and providers").ClickAsync();
        await page.GetByLabel("Search models").FillAsync("no-such-model");
        await Assertions.Expect(page.GetByText("No model matches.")).ToBeVisibleAsync();
        await Row("anthropic").ClickAsync();
        await page.GetByLabel("API key").FillAsync("sk-ant-a-key-for-the-test");
        await Button("Store the key").ClickAsync();
        await Assertions.Expect(status).ToHaveTextAsync("Stored the key.");
        Assert.Contains("sk-ant-a-key-for-the-test", await File.ReadAllTextAsync(secrets, Cancellation));
        Assert.Equal(1, confirmations);

        // One check covers the next minutes.
        await Button("Remove the key").ClickAsync();
        await Button("Remove it").ClickAsync();
        await Assertions.Expect(status).ToHaveTextAsync("Removed the key.");
        Assert.DoesNotContain("sk-ant-a-key-for-the-test", await File.ReadAllTextAsync(secrets, Cancellation));
        Assert.Equal(1, confirmations);
        Assert.Empty(refused);
    }

    [Fact]
    public async Task A_sign_in_is_stored_replaced_and_removed_in_the_vault()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        var (_, page, refused, _) = await PairAsync(browser);
        ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        ILocator Row(string name) => page.Locator(".row").Filter(new() { HasText = name });
        var status = page.GetByRole(AriaRole.Status);

        await page.GetByRole(AriaRole.Link, new() { Name = "More" }).ClickAsync();
        await Row("Vault").ClickAsync();
        await Button("Add a sign-in").ClickAsync();
        await page.GetByLabel("Name", new() { Exact = true }).FillAsync("github");
        await page.GetByLabel("Site").FillAsync("https://github.com");
        await page.GetByLabel("Username").FillAsync("octo");
        await page.GetByLabel("Password").FillAsync("a-password-for-the-test");
        await Button("Store").ClickAsync();
        await Assertions.Expect(status).ToHaveTextAsync("Stored the sign-in.");
        await Assertions.Expect(page.Locator(".facts")).ToContainTextAsync("https://github.com");

        await Button("Replace").ClickAsync();
        await Assertions.Expect(page.GetByLabel("Username")).ToHaveValueAsync("octo");
        await page.GetByLabel("Username").FillAsync("octocat");
        await page.GetByLabel("Password").FillAsync("another-password-for-the-test");
        await Button("Store").ClickAsync();
        await Assertions.Expect(page.Locator(".facts")).ToContainTextAsync("octocat");

        await Button("Remove").ClickAsync();
        await Button("Remove it").ClickAsync();
        await Assertions.Expect(page.GetByText("No sign-ins are stored.")).ToBeVisibleAsync();
        Assert.Empty(refused);
    }

    [Fact]
    public async Task Telegram_is_set_up_paired_and_turned_off()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        using var stand = StandInTelegram(TestPorts.Next());
        var (_, page, refused, _) = await PairAsync(browser);
        ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        ILocator Row(string name) => page.Locator(".row").Filter(new() { HasText = name });
        var status = page.GetByRole(AriaRole.Status);

        await page.GetByRole(AriaRole.Link, new() { Name = "More" }).ClickAsync();
        await Row("the bot and its chat").ClickAsync();
        await page.GetByLabel("Bot token").FillAsync("123456:a-token-for-the-test-only-0000000");
        await Button("Store the token").ClickAsync();
        await Assertions.Expect(status).ToHaveTextAsync("Stored the token.");
        await Assertions.Expect(page.Locator(".facts")).ToContainTextAsync("@enkidu_test_bot");

        await Button("Pair a chat").ClickAsync();
        await Assertions.Expect(page.Locator(".pane code")).ToHaveTextAsync(new Regex("^/pair [0-9]{6}$"));

        await Button("Turn Telegram off").ClickAsync();
        await Button("Turn it off").ClickAsync();
        await Assertions.Expect(status).ToHaveTextAsync("Telegram is off.");
        Assert.DoesNotContain("123456:", await File.ReadAllTextAsync(_home.Paths.SecretsFile, Cancellation));

        // The bot that only sends is set up on a page of its own.
        await Button("Back").ClickAsync();
        await Row("a second bot that only sends").ClickAsync();
        await page.GetByLabel("Bot token").FillAsync("654321:a-token-for-the-test-only-0000000");
        await Button("Store the token").ClickAsync();
        await Assertions.Expect(status).ToHaveTextAsync("Stored the token.");
        await Button("Pair a chat").ClickAsync();
        await Assertions.Expect(page.Locator(".pane code")).ToHaveTextAsync(new Regex("^/pair [0-9]{6}$"));
        await Button("Turn off").ClickAsync();
        await Button("Turn it off").ClickAsync();
        await Assertions.Expect(status).ToHaveTextAsync("Notifications on Telegram are off.");
        Assert.DoesNotContain("654321:", await File.ReadAllTextAsync(_home.Paths.SecretsFile, Cancellation));
        Assert.Empty(refused);
    }

    // Telegram as far as this reaches it: the bot is told who it is, and there is never anything new.
    private HttpListener StandInTelegram(int port)
    {
        _telegram = $"http://localhost:{port}/";
        var listener = new HttpListener();
        listener.Prefixes.Add(_telegram);
        listener.Start();
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                var context = await listener.GetContextAsync();
                _ = Task.Run(async () =>
                {
                    var asked = context.Request.Url!.AbsolutePath;
                    if (asked.EndsWith("/getUpdates", StringComparison.Ordinal))
                    {
                        await Task.Delay(1000);
                    }

                    var result = asked.EndsWith("/getMe", StringComparison.Ordinal)
                        ? """{"id":1,"is_bot":true,"username":"enkidu_test_bot"}"""
                        : asked.EndsWith("/getUpdates", StringComparison.Ordinal) ? "[]" : "true";
                    await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes($$"""{"ok":true,"result":{{result}}}"""));
                    context.Response.Close();
                });
            }
        });
        return listener;
    }

    [Fact]
    public async Task Usage_is_shown_the_time_zone_set_and_a_backup_downloaded()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        using var model = new StubOpenRouter(TestPorts.Next(), "Noted.");
        var (_, page, refused, _) = await PairAsync(browser, model);
        ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        ILocator Row(string name) => page.Locator(".row").Filter(new() { HasText = name });
        var status = page.GetByRole(AriaRole.Status);
        var confirmations = 0;
        page.Request += (_, request) => confirmations += request.Url.EndsWith("/auth/confirm", StringComparison.Ordinal) ? 1 : 0;

        await page.GotoAsync(new Uri(new Uri(page.Url), "/#/chats").ToString());
        await Button("New chat").ClickAsync();
        await Button("Start chat").ClickAsync();
        await page.GetByLabel("Message").FillAsync("Hello");
        await Button("Send").ClickAsync();
        await Assertions.Expect(page.Locator(".it")).ToContainTextAsync(["Noted."]);

        await page.GotoAsync(new Uri(new Uri(page.Url), "/#/more").ToString());
        await Row("what the models cost").ClickAsync();
        var spent = page.GetByRole(AriaRole.List, new() { Name = "Spent" });
        await Assertions.Expect(spent).ToContainTextAsync("deepseek-v4.1-flash");
        await Button("Purpose").ClickAsync();
        await Assertions.Expect(spent).ToContainTextAsync("reply");
        await Button("7 days").ClickAsync();
        await Assertions.Expect(spent).ToContainTextAsync("reply");

        await page.GotoAsync(new Uri(new Uri(page.Url), "/#/settings").ToString());
        await ChooseAsync(page, page.GetByLabel("Time zone", new() { Exact = true }), "Asia/Kolkata", search: "kolkata");
        await Assertions.Expect(status).ToHaveTextAsync("Saved.");
        Assert.Contains("Asia/Kolkata", await File.ReadAllTextAsync(_home.Paths.ConfigFile, Cancellation));

        await page.GotoAsync(new Uri(new Uri(page.Url), "/#/server").ToString());
        await Assertions.Expect(page.Locator(".facts")).ToContainTextAsync("Port");
        var download = await page.RunAndWaitForDownloadAsync(() => Button("Download a backup").ClickAsync());
        Assert.StartsWith("enkidu-backup-", download.SuggestedFilename);
        Assert.Null(await download.FailureAsync());
        Assert.Equal(1, confirmations);
        Assert.Empty(refused);
    }

    [Fact]
    public async Task The_limits_are_set_in_the_app_and_what_it_remembers_is_read_and_changed()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        using var model = new StubOpenRouter(TestPorts.Next(), "Noted.");
        var (_, page, refused, _) = await PairAsync(browser, model);
        ILocator Button(string name) => page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        ILocator Row(string name) => page.Locator(".row").Filter(new() { HasText = name });
        var status = page.GetByRole(AriaRole.Status);
        var alert = page.GetByRole(AriaRole.Alert);
        var confirmations = 0;
        page.Request += (_, request) => confirmations += request.Url.EndsWith("/auth/confirm", StringComparison.Ordinal) ? 1 : 0;
        Task<string> ConfigAsync() => File.ReadAllTextAsync(_home.Paths.ConfigFile, Cancellation);
        var folder = Directory.CreateDirectory(Path.Combine(_home.Paths.Home, "desk")).FullName;

        await page.GotoAsync(new Uri(new Uri(page.Url), "/#/more").ToString());
        await Row("models, limits").ClickAsync();
        var cap = page.GetByLabel("Most that tasks may spend in a day, in dollars");
        var chatFolder = page.GetByLabel("Folder a chat works in");

        // There is nothing to save until something is typed.
        await Assertions.Expect(cap).ToHaveValueAsync("");
        await Assertions.Expect(Button("Save")).ToHaveCountAsync(0);
        await cap.FillAsync("2.5");
        await Button("Save").ClickAsync();
        await Assertions.Expect(status).ToHaveTextAsync("Saved.");
        Assert.Contains("daily_usd: 2.5", await ConfigAsync());
        Assert.Equal(1, confirmations);

        await chatFolder.FillAsync("desk");
        await Button("Save").ClickAsync();
        await Assertions.Expect(alert).ToHaveTextAsync("Give the folder's full path.");
        await chatFolder.FillAsync(folder);
        await Button("Save").ClickAsync();
        await Assertions.Expect(status).ToHaveTextAsync("Saved.");
        Assert.Contains(folder, await ConfigAsync());

        await page.ReloadAsync();
        await Assertions.Expect(cap).ToHaveValueAsync("2.5");
        await Assertions.Expect(chatFolder).ToHaveValueAsync(folder);

        await page.GotoAsync(new Uri(new Uri(page.Url), "/#/more").ToString());
        await Row("what it remembers").ClickAsync();
        await Row("About you").ClickAsync();
        var text = page.GetByRole(AriaRole.Textbox, new() { Name = "About you" });
        await text.FillAsync("- Reads on the train");
        await Button("Save").ClickAsync();
        await Assertions.Expect(status).ToHaveTextAsync("Saved.");
        Assert.Equal("- Reads on the train", (await File.ReadAllTextAsync(_home.Paths.UserFile, Cancellation)).Trim());
        await Assertions.Expect(page.GetByText("21 of 6000 characters")).ToBeVisibleAsync();
        await Assertions.Expect(Button("Save")).ToHaveCountAsync(0);

        // What was saved there since it was read is not written over.
        await File.WriteAllTextAsync(_home.Paths.UserFile, "- Saved by an agent\n", Cancellation);
        await text.FillAsync("- Mine");
        await Button("Save").ClickAsync();
        await Assertions.Expect(alert).ToContainTextAsync("changed meanwhile");
        await Assertions.Expect(text).ToHaveValueAsync("- Mine");
        Assert.Equal("- Saved by an agent\n", await File.ReadAllTextAsync(_home.Paths.UserFile, Cancellation));

        await page.GotoAsync(new Uri(new Uri(page.Url), "/#/changes").ToString());
        await Assertions.Expect(page.GetByText("Change what is known about the user, in USER.md")).ToBeVisibleAsync();
        Assert.Empty(refused);
    }

    [Fact]
    public async Task What_runs_and_what_asks_is_set_in_the_app_for_everywhere_a_space_and_an_agent()
    {
        SkipWithoutTheApp();
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await LaunchAsync(playwright);
        using var model = new StubOpenRouter(TestPorts.Next(), "Noted.");
        var (_, page, refused, _) = await PairAsync(browser, model);
        var space = Directory.CreateDirectory(Path.Combine(_home.Paths.SpacesDirectory, "work")).FullName;
        await File.WriteAllTextAsync(Path.Combine(space, "SPACE.md"), "---\nname: work\ndescription: Work.\n---\n", Cancellation);
        var confirmations = 0;
        page.Request += (_, request) => confirmations += request.Url.EndsWith("/auth/confirm", StringComparison.Ordinal) ? 1 : 0;
        ILocator Rule(string tool, string rule) => page.GetByRole(AriaRole.Group, new() { Name = tool, Exact = true })
            .GetByRole(AriaRole.Button, new() { Name = rule, Exact = true });
        ILocator Line(string tool) => page.Locator(".rule").Filter(new() { Has = page.GetByRole(AriaRole.Group, new() { Name = tool, Exact = true }) });
        var place = page.GetByLabel("Rules for", new() { Exact = true });
        Task<string> FileAsync(string path) => File.ReadAllTextAsync(path, Cancellation);

        await page.GotoAsync(new Uri(new Uri(page.Url), "/#/more").ToString());
        await page.Locator(".row").Filter(new() { HasText = "what runs, what asks" }).ClickAsync();
        await Assertions.Expect(Rule("Run commands", "Ask")).ToHaveAttributeAsync("aria-pressed", "true");
        await Rule("Run commands", "Never").ClickAsync();
        await Assertions.Expect(Rule("Run commands", "Never")).ToHaveAttributeAsync("aria-pressed", "true");
        Assert.Contains("shell: deny", await FileAsync(_home.Paths.PolicyFile));

        // What is never allowed everywhere cannot be loosened; the rest of a space follows until it says otherwise.
        await ChooseAsync(page, place, "work");
        await Assertions.Expect(Line("Run commands")).ToContainTextAsync("never, everywhere");
        await Assertions.Expect(Rule("Run commands", "Allow")).ToBeDisabledAsync();
        await Assertions.Expect(Line("Open a web page")).ToContainTextAsync("everywhere: ask");
        await Assertions.Expect(page.Locator(".rule button[aria-pressed='true']")).ToHaveCountAsync(0);
        await Rule("Open a web page", "Allow").ClickAsync();
        await Assertions.Expect(Rule("Open a web page", "Allow")).ToHaveAttributeAsync("aria-pressed", "true");
        Assert.Contains("web_fetch: allow", await FileAsync(_home.Paths.SpacePolicyFile("work")));

        // The place stays chosen, and pressing the pressed one takes the rule out.
        await page.ReloadAsync();
        await Rule("Open a web page", "Allow").ClickAsync();
        await Assertions.Expect(Rule("Open a web page", "Allow")).ToHaveAttributeAsync("aria-pressed", "false");
        Assert.DoesNotContain("web_fetch", await FileAsync(_home.Paths.SpacePolicyFile("work")));

        await ChooseAsync(page, place, "Enkidu");
        await Rule("Write files", "Never").ClickAsync();
        await Assertions.Expect(Rule("Write files", "Never")).ToHaveAttributeAsync("aria-pressed", "true");
        Assert.Contains("write_file: deny", await FileAsync(_home.Paths.AgentPolicyFile("enkidu")));
        // One use of the passkey covers the changes of the next minutes.
        Assert.Equal(1, confirmations);
        Assert.Empty(refused);
    }

    // Opens a selector and presses one of what it lists, narrowing a long list first.
    private static async Task ChooseAsync(IPage page, ILocator field, string title, string? search = null)
    {
        await field.ClickAsync();
        var list = page.GetByRole(AriaRole.Dialog);
        if (search is not null)
        {
            await list.GetByRole(AriaRole.Searchbox).FillAsync(search);
        }

        await list.Locator(".row").Filter(new() { Has = page.GetByText(title, new() { Exact = true }) }).ClickAsync();
        await Assertions.Expect(list).ToHaveCountAsync(0);
    }

    private static async Task<TaskCompletionSource> HoldUploadsAsync(IPage page)
    {
        var held = new TaskCompletionSource();
        await page.UnrouteAsync("**/files?name=*");
        await page.RouteAsync("**/files?name=*", async route =>
        {
            await held.Task;
            await route.ContinueAsync();
        });
        return held;
    }

    private static FilePayload Upload(string name, string type, ReadOnlySpan<byte> content) =>
        new() { Name = name, MimeType = type, Buffer = content.ToArray() };

    // Leaves the app and delivers a push message to its worker, which is then reached through the browser's own tools.
    private static async Task<WorkerSession> PushAsync(IBrowser browser, IPage page, string origin, string message)
    {
        var devtools = await page.Context.NewCDPSessionAsync(page);
        var registration = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        devtools.Event("ServiceWorker.workerRegistrationUpdated").OnEvent += (_, updated) =>
        {
            foreach (var found in updated!.Value.GetProperty("registrations").EnumerateArray())
            {
                registration.TrySetResult(found.GetProperty("registrationId").GetString()!);
            }
        };
        await devtools.SendAsync("ServiceWorker.enable");
        var id = await registration.Task.WaitAsync(TimeSpan.FromSeconds(10), Cancellation);
        await page.GotoAsync("about:blank");
        await devtools.SendAsync("ServiceWorker.deliverPushMessage", new Dictionary<string, object>
        {
            ["origin"] = origin,
            ["registrationId"] = id,
            ["data"] = message,
        });
        return await WorkerSession.AttachAsync(browser, $"{origin}/sw.js");
    }

    private static void SkipWithoutTheApp() => Assert.SkipUnless(
        Environment.GetEnvironmentVariable("ENKIDU_TEST_PROGRAM") is { Length: > 0 }
            || Directory.Exists(Path.Combine(PublishedProgram.RepositoryRoot, "src", "Enkidu.Web", "dist")),
        "The web app is not built.");

    /// <summary>A service with the web app on, and a phone's browser that has just added itself.</summary>
    private async Task<(string On, IPage Page, List<string> Refused, int Port)> PairAsync(IBrowser browser, StubOpenRouter? model = null)
    {
        _program = await PublishedProgram.PathAsync();

        // The service is started by the first command, and takes where its model is from it.
        _model = model;
        var (servicePort, webPort) = (TestPorts.Next(), TestPorts.Next());
        Directory.CreateDirectory(_home.Paths.Home);
        await File.WriteAllTextAsync(_home.Paths.ConfigFile, $"service:\n  port: {servicePort}\nsandbox:\n  mode: off\n", Cancellation);
        // Starts the service, saves the address and starts it again with the web app on.
        var on = await RunAsync("web", "on", "localhost", "--port", $"{webPort}");
        var refused = new List<string>();
        var page = await OpenAsync(browser, webPort, name: null, refused);
        return (on, page, refused, webPort);
    }

    /// <summary>A phone's browser that adds itself with a new code, by the given name or the one offered.</summary>
    private async Task<IPage> OpenAsync(IBrowser browser, int webPort, string? name, List<string> refused)
    {
        var code = (await RunAsync("web", "pair")).Split('\n').Single(line => line.StartsWith("    ", StringComparison.Ordinal)).Trim();
        var context = await browser.NewContextAsync(new() { ViewportSize = new() { Width = 360, Height = 800 }, ColorScheme = ColorScheme.Light });
        var page = await context.NewPageAsync();
        page.Console += (_, message) =>
        {
            if (message.Text.Contains("Content Security Policy", StringComparison.Ordinal))
            {
                refused.Add(message.Text);
            }
        };
        page.PageError += (_, error) => refused.Add(error);
        page.Dialog += (_, dialog) => refused.Add(dialog.Message);
        await AddAuthenticatorAsync(context, page);

        await page.GotoAsync($"http://localhost:{webPort}/");
        await page.GetByLabel("Pairing code").FillAsync(code.ToLowerInvariant());
        if (name is not null)
        {
            await page.GetByLabel("Name this phone").FillAsync(name);
        }

        await page.GetByRole(AriaRole.Button, new() { Name = "Continue with passkey" }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "All clear" })).ToBeVisibleAsync();
        return page;
    }

    private static async Task AddAuthenticatorAsync(IBrowserContext context, IPage page)
    {
        var devtools = await context.NewCDPSessionAsync(page);
        await devtools.SendAsync("WebAuthn.enable");
        await devtools.SendAsync("WebAuthn.addVirtualAuthenticator", new Dictionary<string, object>
        {
            ["options"] = new Dictionary<string, object>
            {
                ["protocol"] = "ctap2",
                ["transport"] = "internal",
                ["hasResidentKey"] = true,
                ["hasUserVerification"] = true,
                ["isUserVerified"] = true,
                ["automaticPresenceSimulation"] = true,
            },
        });
    }

    // A browser that is already on the computer, so that nothing is downloaded. There is none for Linux on ARM.
    private static async Task<IBrowser> LaunchAsync(IPlaywright playwright)
    {
        var reasons = new List<string>();
        foreach (var channel in new[] { "chrome", "msedge" })
        {
            try
            {
                // The microphone is a made-up one that needs no asking, for what is said to the app.
                return await playwright.Chromium.LaunchAsync(
                    new() { Channel = channel, Args = ["--use-fake-device-for-media-stream", "--use-fake-ui-for-media-stream"] });
            }
            catch (PlaywrightException exception)
            {
                reasons.Add(exception.Message);
            }
        }

        // On the build machines that have one, a browser that does not start is a failure and not a reason to pass over it.
        Assert.SkipWhen(
            Environment.GetEnvironmentVariable("CI") != "true" || RuntimeInformation.OSArchitecture == Architecture.Arm64,
            "Neither Chrome nor Edge starts here.");
        throw new InvalidOperationException($"No browser started. {string.Join(' ', reasons)}");
    }

    private async Task<string> RunAsync(params string[] arguments)
    {
        var start = new ProcessStartInfo(_program!, arguments) { RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["ENKIDU_HOME"] = _home.Paths.Home;
        start.Environment["ENKIDU_CONFIG_DIR"] = _home.Paths.ConfigDirectory;
        start.Environment.Remove(Secrets.ApiTokenName);
        // No model is reached, and no key from the environment this runs in is used.
        foreach (var provider in ProviderTable.All)
        {
            start.Environment[provider.AddressVariable] = _model?.Address ?? "http://127.0.0.1:1/";
            if (provider.KeyName is { } keyName)
            {
                start.Environment.Remove(keyName);
            }
        }

        if (_model is not null)
        {
            start.Environment[ProviderTable.OpenRouterKeyName] = "sk-or-stand-in";
        }

        // Nor is Telegram reached.
        start.Environment["ENKIDU_TELEGRAM_ADDRESS"] = _telegram ?? "http://127.0.0.1:1/";
        start.Environment["ENKIDU_GOOGLE_ADDRESS"] = _google ?? "http://127.0.0.1:1/";
        start.Environment["ENKIDU_MICROSOFT_ADDRESS"] = _microsoft ?? "http://127.0.0.1:1/";
        using var process = Process.Start(start)!;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
        var errors = process.StandardError.ReadToEndAsync(deadline.Token);
        await process.WaitForExitAsync(deadline.Token);
        Assert.True(process.ExitCode == 0, $"enkidu {string.Join(' ', arguments)} failed: {await errors}");
        return (await output).ReplaceLineEndings("\n");
    }
}
