using Microsoft.AspNetCore.Components;
using Pounce.Web.Layout;
using Pounce.Web.Pages;

namespace Pounce.Web.Tests;

public class PageTests : WebTest
{
    [Fact]
    public void Empty_watch_list_says_what_will_appear()
    {
        var page = Render<Home>();

        Assert.Equal("Watch list - Pounce", TitleOf(page));
        Assert.Equal("Watch list", Assert.Single(page.FindAll("h1")).TextContent);
        Assert.Contains("Products you watch will appear here", page.Markup);
    }

    [Fact]
    public void Page_not_found_offers_a_way_back()
    {
        var page = Render<NotFound>();

        Assert.Equal("Page not found - Pounce", TitleOf(page));
        Assert.Single(page.FindAll("h1"));
        Assert.Equal("/", page.Find("a").GetAttribute("href"));
    }

    [Theory]
    [InlineData(false, "light")]
    [InlineData(true, "dark")]
    public void Companion_matches_the_mode_and_is_hidden_from_screen_readers(bool dark, string version)
    {
        var cat = Render<CascadingValue<bool>>(mode => mode
            .Add(m => m.Name, "IsDarkMode").Add(m => m.Value, dark).AddChildContent<Companion>()).Find("img");

        Assert.Equal($"brand/companion/pounce-companion-{version}.svg", cat.GetAttribute("src"));
        Assert.Equal("", cat.GetAttribute("alt"));
    }
}
