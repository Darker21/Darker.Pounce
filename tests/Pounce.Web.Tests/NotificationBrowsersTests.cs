using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using Pounce.Web.Alerts;

namespace Pounce.Web.Tests;

public sealed class FakeBrowsers : INotificationBrowsers, IThisBrowser
{
    public BrowserList? Answer { get; set; } = new("the key", []);
    public BrowserState State { get; set; } = new("ready", "Chrome on Windows", null);
    public PushSubscription? Subscription { get; set; } = new("https://push.example/a", "p", "a");
    public bool Works { get; set; } = true;
    public List<string> Calls { get; } = [];

    public Task<BrowserList?> ListAsync() => Task.FromResult(Answer);

    public Task<AddedBrowser?> AddAsync(string name, PushSubscription subscription)
    {
        Calls.Add($"add {name}");
        if (!Works) return Task.FromResult<AddedBrowser?>(null);
        var added = new AddedBrowser(Guid.NewGuid(), name);
        Answer = Answer! with { Browsers = [.. Answer.Browsers, added] };
        return Task.FromResult<AddedBrowser?>(added);
    }

    private AddedBrowser? _removed;

    public Task<bool> RemoveAsync(Guid id)
    {
        Calls.Add("remove");
        if (!Works) return Task.FromResult(false);
        _removed = Answer!.Browsers.Single(b => b.Id == id);
        Answer = Answer with { Browsers = [.. Answer.Browsers.Where(b => b.Id != id)] };
        return Task.FromResult(true);
    }

    public Task<bool> UndoRemoveAsync(Guid id)
    {
        Calls.Add("undo");
        if (Works) Answer = Answer! with { Browsers = [.. Answer.Browsers, _removed!] };
        return Task.FromResult(Works);
    }

    public Task<BrowserState> StateAsync() => Task.FromResult(State);

    public Task? Asking { get; set; }

    public async Task<PushSubscription?> SubscribeAsync(string publicKey)
    {
        Calls.Add($"ask with {publicKey}");
        if (Asking is not null) await Asking;
        return Subscription;
    }

    public Task RememberAsync(Guid id)
    {
        State = State with { AddedId = id };
        return Task.CompletedTask;
    }
}

public class NotificationBrowsersTests : WebTest
{
    private static readonly AddedBrowser Phone = new(Guid.NewGuid(), "Safari on iPhone");

    // Other pages' tests start without it.
    public NotificationBrowsersTests() => Browsers.Answer = new("the key", []);

    private IRenderedComponent<IComponent> Open() => Render(builder =>
    {
        builder.OpenComponent<MudSnackbarProvider>(0);
        builder.CloseComponent();
        builder.OpenComponent<BrowserCard>(1);
        builder.CloseComponent();
    });

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<IComponent> page, string text) => page.FindAll("button").Single(b => b.TextContent.Trim() == text);

    [Fact]
    public void Nothing_shows_until_signing_is_set_up()
    {
        Browsers.Answer = new(null, []);

        Assert.Empty(Open().FindAll("h2"));
    }

    [Fact]
    public void Permission_is_only_asked_for_when_the_button_is_pressed()
    {
        var page = Open();
        Assert.Empty(Browsers.Calls);

        Button(page, "Add this browser").Click();

        Assert.Equal(["ask with the key", "add Chrome on Windows"], Browsers.Calls);
        Assert.Contains(page.FindAll("[role=status]"), s => s.TextContent.Contains("Chrome on Windows added"));
        Assert.Contains("Chrome on Windows (this one)", page.Find("li").TextContent);
        Assert.DoesNotContain(page.FindAll("button"), b => b.TextContent.Trim() == "Add this browser");
    }

    [Fact]
    public void Slow_browser_says_it_is_being_added_and_is_only_asked_once()
    {
        var asking = new TaskCompletionSource();
        Browsers.Asking = asking.Task;
        var page = Open();

        Button(page, "Add this browser").Click();
        Button(page, "Add this browser").Click();

        Assert.Contains(page.FindAll("[role=status]"), s => s.TextContent.Contains("Adding this browser"));
        asking.SetResult();
        page.WaitForAssertion(() => Assert.Contains(page.FindAll("[role=status]"), s => s.TextContent.Contains("Chrome on Windows added")));
        Assert.Equal(["ask with the key", "add Chrome on Windows"], Browsers.Calls);
    }

    [Fact]
    public void Refusing_or_failing_is_explained()
    {
        Browsers.Subscription = null;
        var page = Open();
        Button(page, "Add this browser").Click();
        Assert.Contains("Allow notifications when it asks", page.Find("[role=alert]").TextContent);
        Assert.Equal(["ask with the key"], Browsers.Calls);

        (Browsers.Subscription, Browsers.Works) = (new("https://push.example/a", "p", "a"), false);
        Button(page, "Add this browser").Click();
        Assert.Contains("Check your connection", page.Find("[role=alert]").TextContent);
    }

    [Theory]
    [InlineData("blocked", "Allow them in the browser’s settings")]
    [InlineData("home-screen", "Add to Home Screen")]
    [InlineData("none", "can’t show notifications")]
    public void Browser_that_cannot_be_added_says_why(string support, string expected)
    {
        Browsers.State = new(support, "Safari on iPhone", null);
        var page = Open();

        Assert.Contains(expected, page.Markup);
        Assert.DoesNotContain(page.FindAll("button"), b => b.TextContent.Trim() == "Add this browser");
    }

    [Fact]
    public void Browser_can_be_removed_and_undone()
    {
        Browsers.Answer = new("the key", [Phone]);
        var page = Open();

        page.Find("button[aria-label='Remove Safari on iPhone']").Click();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("li")));
        page.WaitForAssertion(() => Button(page, "Undo"));
        Button(page, "Undo").Click();

        page.WaitForAssertion(() => Assert.Contains(page.FindAll("[role=status]"), s => s.TextContent.Contains("Safari on iPhone is back")));
        Assert.Single(page.FindAll("li"));
        Assert.Equal(["remove", "undo"], Browsers.Calls);
    }

    [Fact]
    public void Browser_that_was_not_removed_stays()
    {
        (Browsers.Answer, Browsers.Works) = (new("the key", [Phone]), false);
        var page = Open();

        page.Find("button[aria-label='Remove Safari on iPhone']").Click();

        Assert.Contains("Pounce couldn’t remove Safari on iPhone", page.Find("[role=alert]").TextContent);
        Assert.Single(page.FindAll("li"));
    }

    [Fact]
    public async Task This_browser_is_asked_through_its_script()
    {
        var script = JSInterop.SetupModule("./js/this-browser.js");
        var id = Guid.NewGuid();
        script.Setup<BrowserState>("state").SetResult(new("ready", "Firefox on Linux", id));
        script.Setup<PushSubscription?>("subscribe", "the key").SetResult(null);
        script.SetupVoid("remember", id).SetVoidResult();
        var browser = new ThisBrowser(JSInterop.JSRuntime);

        Assert.Equal(id, (await browser.StateAsync()).AddedId);
        Assert.Null(await browser.SubscribeAsync("the key"));
        await browser.RememberAsync(id);

        script.VerifyInvoke("remember");
    }

    [Fact]
    public async Task Changes_are_sent_to_the_api()
    {
        var api = new FakeApi();
        var client = new NotificationBrowsers(new HttpClient(api) { BaseAddress = new Uri("https://pounce.example/") });

        Assert.Equal(Phone, await client.AddAsync("Safari on iPhone", new("https://push.example/a", "p", "b")));
        Assert.True(await client.RemoveAsync(Phone.Id));
        Assert.True(await client.UndoRemoveAsync(Phone.Id));
        Assert.Equal("the key", (await client.ListAsync())!.PublicKey);

        Assert.Equal(
        [
            "POST /api/browsers {\"name\":\"Safari on iPhone\",\"endpoint\":\"https://push.example/a\",\"p256dh\":\"p\",\"auth\":\"b\"}",
            $"DELETE /api/browsers/{Phone.Id} ",
            $"POST /api/browsers/{Phone.Id}/undo-remove ",
            "GET /api/browsers ",
        ], api.Requests);
    }

    private sealed class FakeApi : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add($"{request.Method} {request.RequestUri!.PathAndQuery} {(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken))}");
            return request.Method == HttpMethod.Get ? new(HttpStatusCode.OK) { Content = JsonContent.Create(new BrowserList("the key", [])) }
                : request.Content is not null ? new(HttpStatusCode.Created) { Content = JsonContent.Create(Phone) }
                : new(HttpStatusCode.NoContent);
        }
    }
}
