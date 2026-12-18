using System.Reflection;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using Pounce.Web.Layout;
using Pounce.Web.Login;

namespace Pounce.Web.Tests;

public class SignInTests : BunitContext
{
    private sealed class FakeAccounts : IAccountService
    {
        public Account Answer { get; set; } = new(AccountState.Ready, "Owner");
        public int Asked { get; private set; }

        public Task<Account> GetAsync()
        {
            Asked++;
            return Task.FromResult(Answer);
        }
    }

    private readonly FakeAccounts _accounts = new();
    private readonly BunitAuthorizationContext _signIn;

    public SignInTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddSingleton<IAccountService>(_accounts);
        _signIn = this.AddAuthorization();
    }

    private IRenderedComponent<MainLayout> ShowLayout() =>
        Render<MainLayout>(layout => layout.Add(l => l.Body, "<p>page</p>"));

    [Fact]
    public void Signed_in_person_sees_their_email_and_role_in_the_account_menu()
    {
        _signIn.SetAuthorized("owner@pounce.example");
        var layout = ShowLayout();

        layout.Find("button[aria-label='Your account']").Click();

        layout.WaitForAssertion(() =>
        {
            var menu = layout.FindComponent<MudPopoverProvider>().Markup;
            Assert.Contains("owner@pounce.example", menu);
            Assert.Contains("Owner", menu);
            Assert.Contains("Sign out", menu);
        });
    }

    [Fact]
    public void Api_is_asked_once_however_many_pages_are_shown()
    {
        _signIn.SetAuthorized("owner@pounce.example");
        var layout = ShowLayout();

        layout.Render(l => l.Add(x => x.Body, "<p>another page</p>"));

        Assert.Equal(1, _accounts.Asked);
    }

    [Fact]
    public void Signed_out_person_has_no_account_menu_and_the_api_is_left_alone()
    {
        var layout = ShowLayout();

        Assert.Empty(layout.FindAll("button[aria-label='Your account']"));
        Assert.Equal(0, _accounts.Asked);
    }

    [Theory]
    [InlineData(AccountState.Ready, null)]
    [InlineData(AccountState.NoRole, "Your account isn’t ready yet")]
    [InlineData(AccountState.Unavailable, "Pounce can’t reach its server")]
    public void Account_problems_are_explained(AccountState state, string? message)
    {
        _accounts.Answer = new Account(state);
        _signIn.SetAuthorized("someone@pounce.example");

        var alerts = ShowLayout().FindAll(".mud-alert");

        if (message is null) Assert.Empty(alerts);
        else Assert.Contains(message, Assert.Single(alerts).TextContent);
    }

    [Fact]
    public void Only_sign_in_and_not_found_pages_are_open_to_everyone()
    {
        var pages = typeof(MainLayout).Assembly.GetTypes().Where(t => t.GetCustomAttribute<RouteAttribute>() is not null).ToList();

        Assert.All(pages, page => Assert.NotNull(page.GetCustomAttribute<AuthorizeAttribute>()));
        Assert.Equal(["Authentication", "NotFound"], pages.Where(p => p.GetCustomAttribute<AllowAnonymousAttribute>() is not null).Select(p => p.Name).Order());
    }
}
