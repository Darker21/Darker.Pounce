using Bunit.TestDoubles;
using Pounce.Web.Pages;

namespace Pounce.Web.Tests;

/// <summary>Who can reach which page.</summary>
public class AppTests : WebTest
{
    private readonly BunitAuthorizationContext _signIn;

    public AppTests()
    {
        _signIn = this.AddAuthorization();
        ComponentFactories.AddStub<Authentication>("the sign-in page");
    }

    [Fact]
    public void Signed_in_person_sees_the_watch_list()
    {
        _signIn.SetAuthorized("owner@pounce.example");

        var app = Render<App>();

        Assert.Equal("Watch list", app.Find("h1").TextContent);
    }

    [Fact]
    public void Signed_out_person_is_sent_to_sign_in()
    {
        var app = Render<App>();

        app.WaitForAssertion(() => Assert.Contains("the sign-in page", app.Markup));
        Assert.DoesNotContain("Watch list", app.Markup);
        Assert.Equal("http://localhost/authentication/login", Navigation.Uri);
    }

    [Fact]
    public void Unknown_address_shows_page_not_found_to_anyone()
    {
        Navigation.NavigateTo("no/such/page");

        Assert.Equal("Page not found", Render<App>().Find("h1").TextContent);
    }

    [Fact]
    public void Nothing_is_shown_while_checking_who_is_signed_in()
    {
        _signIn.SetAuthorizing();

        var app = Render<App>();

        Assert.Contains(app.FindAll("[role=status]"), status => status.TextContent.Trim() == "Loading Pounce");
        Assert.Empty(app.FindAll("h1"));
    }
}
