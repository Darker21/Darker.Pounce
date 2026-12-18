using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Pounce.Web.Login;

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

/// <summary>Sets up what every component needs. Nothing here reaches a browser, the API or a login provider.</summary>
public abstract class WebTest : BunitContext
{
    protected FakeAccounts Accounts { get; } = new();

    protected BunitNavigationManager Navigation => (BunitNavigationManager)Services.GetRequiredService<NavigationManager>();

    protected WebTest()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddSingleton<IAccountService>(Accounts);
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
