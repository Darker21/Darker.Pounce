using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Pounce.Web.Alerts;
using Pounce.Web.Budgets;
using Pounce.Web.Login;
using Pounce.Web.Products;

namespace Pounce.Web.Tests;

public sealed class FakeAccounts : IAccountService
{
    public Account Answer { get; set; } = new(AccountState.Ready, "Owner");
    public int Asked { get; private set; }

    public Task<Account> GetAsync()
    {
        Asked++;
        return Task.FromResult(Answer);
    }
}

public sealed class FakeWatches : IProductWatches
{
    public Func<Task<IReadOnlyList<WatchSummary>?>> List { get; set; } = () => Task.FromResult<IReadOnlyList<WatchSummary>?>([]);
    public List<(Guid RequestId, string[] Names)> Sent { get; } = [];
    public Func<IReadOnlyList<ProductDraft>, IReadOnlyDictionary<string, string[]>?> Answer { get; set; } = _ => new Dictionary<string, string[]>();

    public Task<IReadOnlyList<WatchSummary>?> ListAsync() => List();

    public Func<Guid, Task<(WatchDetails? Watch, bool Answered)>> Show { get; set; } = _ => Task.FromResult<(WatchDetails?, bool)>((null, true));

    public Task<(WatchDetails? Watch, bool Answered)> ShowAsync(Guid id) => Show(id);

    public Task<IReadOnlyDictionary<string, string[]>?> AddAsync(Guid requestId, IReadOnlyList<ProductDraft> products)
    {
        Sent.Add((requestId, [.. products.Select(product => product.Name)]));
        return Task.FromResult(Answer(products));
    }

    public Func<Task<bool>>? Stopping { get; set; }
    public bool CanStop { get; set; } = true;
    public bool? CanUndo { get; set; } = true;
    public List<string> Changes { get; } = [];

    public Task<bool> StopAsync(Guid id)
    {
        Changes.Add($"stop {id}");
        return Stopping?.Invoke() ?? Task.FromResult(CanStop);
    }

    public bool? CanRenew { get; set; } = true;

    public Task<bool?> RenewAsync(Guid id)
    {
        Changes.Add($"renew {id}");
        return Task.FromResult(CanRenew);
    }

    public Task<bool?> UndoStopAsync(Guid id)
    {
        Changes.Add($"undo {id}");
        return Task.FromResult(CanUndo);
    }
}

public sealed class FakeAlerts : IAlertService
{
    public AlertList? Answer { get; set; } = new(0, []);
    public bool CanRead { get; set; } = true;
    public List<string> Calls { get; } = [];

    public Task<AlertList?> ListAsync()
    {
        Calls.Add("list");
        return Task.FromResult(Answer);
    }

    public Task<bool> ReadAsync(Guid id) => MarkAsync($"read {id}", alert => alert.Id == id);

    public Task<bool> ReadAllAsync(DateTimeOffset upTo) => MarkAsync($"read up to {upTo:d MMMM}", alert => alert.CreatedAt <= upTo);

    public bool? CanForward { get; set; } = true;

    public Task<bool?> ForwardAsync(Guid id)
    {
        Calls.Add($"forward {id}");
        if (CanForward is true) Answer = new(0, [.. Answer!.Latest.Select(alert => alert.Id == id ? alert with { Read = true, Forwarding = Forwarding.Done } : alert)]);
        return Task.FromResult(CanForward);
    }

    private async Task<bool> MarkAsync(string call, Func<AlertSummary, bool> chosen)
    {
        // Slow enough that anything not waiting for it would show the old count.
        await Task.Delay(20);
        Calls.Add(call);
        if (!CanRead) return false;
        var alerts = Answer!.Latest.Select(alert => alert with { Read = alert.Read || chosen(alert) }).ToList();
        Answer = new(alerts.Count(alert => !alert.Read), alerts);
        return true;
    }
}

/// <summary>Sets up what every component needs. Nothing here reaches a browser, the API or a login provider.</summary>
public abstract class WebTest : BunitContext
{
    protected FakeAccounts Accounts { get; } = new();
    protected FakeWatches Watches { get; } = new();
    protected FakeAlerts Alerts { get; } = new();
    protected FakeDestinations Destinations { get; } = new();
    protected FakeBudgets Budgets { get; } = new();
    protected FakeBrowsers Browsers { get; } = new() { Answer = new(null, []) };

    protected BunitNavigationManager Navigation => (BunitNavigationManager)Services.GetRequiredService<NavigationManager>();

    protected WebTest()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddSingleton<IAccountService>(Accounts);
        Services.AddSingleton<IProductWatches>(Watches);
        Services.AddSingleton<IAlertService>(Alerts);
        Services.AddSingleton<IAlertDestinations>(Destinations);
        Services.AddSingleton<IBudgetService>(Budgets);
        Services.AddSingleton<INotificationBrowsers>(Browsers);
        Services.AddSingleton<IThisBrowser>(Browsers);
    }

    /// <summary>What the browser tab would say.</summary>
    protected string TitleOf<TComponent>(IRenderedComponent<TComponent> page) where TComponent : class, IComponent =>
        Render(page.FindComponent<PageTitle>().Instance.ChildContent!).Markup;

    /// <summary>Checks the site is on its way to a sign-in or sign-out page, started from inside the site.</summary>
    protected void AssertSentTo(string address, InteractionType interaction)
    {
        var sent = Navigation.History.First();
        Assert.Equal(address, sent.Uri);
        // Blazor refuses to sign anyone out without this, which stops other sites from doing it.
        var request = sent.StateFromJson<InteractiveRequestOptions>();
        Assert.Equal(interaction, request!.Interaction);
    }
}
