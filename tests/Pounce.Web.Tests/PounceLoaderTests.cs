using Pounce.Web.Components;

namespace Pounce.Web.Tests;

public sealed class PounceLoaderTests : WebTest
{
    [Fact]
    public void Says_what_is_happening_and_hides_the_drawing_from_screen_readers()
    {
        var loader = Render<PounceLoader>(set => set.Add(l => l.Label, "Searching 3 shops"));

        Assert.Equal("Searching 3 shops", loader.Find("[role=status]").TextContent.Trim());
        Assert.Equal("true", loader.Find("svg").GetAttribute("aria-hidden"));
        Assert.Contains("96px", loader.Find("[role=status]").GetAttribute("style"));
    }

    [Fact]
    public void Label_is_still_read_out_when_it_is_not_shown()
    {
        var loader = Render<PounceLoader>(set => set
            .Add(l => l.Label, "Searching 3 shops").Add(l => l.ShowLabel, false).Add(l => l.Delay, false).Add(l => l.Width, "64px"));

        Assert.Equal("Searching 3 shops", loader.Find("[role=status] .pounce-sr-only").TextContent);
        Assert.Empty(loader.FindAll(".pounce-loader-label, .pounce-loader-delay"));
        Assert.Contains("64px", loader.Find("[role=status]").GetAttribute("style"));
    }
}
