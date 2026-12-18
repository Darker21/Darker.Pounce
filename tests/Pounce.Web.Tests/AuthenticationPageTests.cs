using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pounce.Web.Pages;

namespace Pounce.Web.Tests;

/// <summary>What people read if signing in or out goes wrong, or once they've signed out.</summary>
public class AuthenticationPageTests : WebTest
{
    public AuthenticationPageTests()
    {
        // These pages need the real sign-in service, which bUnit's placeholder would otherwise replace.
        Services.RemoveAll<AuthenticationStateProvider>();
        Services.AddOidcAuthentication(options =>
        {
            options.ProviderOptions.Authority = "https://login.example";
            options.ProviderOptions.ClientId = "pounce-web";
        });
    }

    [Theory]
    [InlineData("logged-out", "Signed out - Pounce", "You’re signed out", "Sign in")]
    [InlineData("login-failed", "Not signed in - Pounce", "You’re not signed in", "Try again")]
    [InlineData("logout-failed", "Not signed out - Pounce", "You may still be signed in", "Go to watch list")]
    public void Each_outcome_explains_itself_and_offers_one_next_step(string action, string title, string heading, string next)
    {
        var page = Render<Authentication>(p => p.Add(a => a.Action, action));

        Assert.Equal(title, TitleOf(page));
        Assert.Equal(heading, Assert.Single(page.FindAll("h1")).TextContent);
        var link = Assert.Single(page.FindAll("a"));
        Assert.Equal(next, link.TextContent.Trim());
        Assert.Equal("/", link.GetAttribute("href"));
    }

    [Fact]
    public void Reason_for_a_failure_is_not_shown()
    {
        // Blazor passes the reason along in the browser's history.
        Navigation.NavigateTo("authentication/login-failed", new NavigationOptions { HistoryEntryState = "internal-detail" });

        var page = Render<Authentication>(p => p.Add(a => a.Action, "login-failed"));

        Assert.DoesNotContain("internal-detail", page.Markup);
    }
}
