using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using Pounce.Web.Alerts;
using Pounce.Web.Pages;

namespace Pounce.Web.Tests;

public sealed class FakeDestinations : IAlertDestinations
{
    public AlertDestinationList? Answer { get; set; } = new(true, new(true, "https://discord.com/oauth2/authorize?client_id=1", null));
    public ConnectResult Connecting { get; set; } = ConnectResult.Connected;
    public bool? CanDisconnect { get; set; } = true;
    public bool? CanUndo { get; set; } = true;
    public List<string> Calls { get; } = [];

    public Task<AlertDestinationList?> ListAsync() => Task.FromResult(Answer);

    public Task<ConnectResult> ConnectDiscordAsync(string code)
    {
        Calls.Add($"connect {code}");
        return Task.FromResult(Connecting);
    }

    public Task<bool?> DisconnectAsync(Guid id)
    {
        Calls.Add($"disconnect {id}");
        if (CanDisconnect is true) Answer = Answer! with { Discord = Answer.Discord with { Id = null } };
        return Task.FromResult(CanDisconnect);
    }

    public Task<bool?> UndoDisconnectAsync(Guid id)
    {
        Calls.Add($"undo {id}");
        if (CanUndo is true) Answer = Answer! with { Discord = Answer.Discord with { Id = id } };
        return Task.FromResult(CanUndo);
    }
}

public class AlertDestinationsTests : WebTest
{
    private static readonly Guid Channel = Guid.NewGuid();
    private readonly FakeDestinations _destinations = new();

    public AlertDestinationsTests() => Services.AddSingleton<IAlertDestinations>(_destinations);

    private IRenderedComponent<IComponent> Open(string address = "alerts")
    {
        Navigation.NavigateTo(address);
        return Render(builder =>
        {
            builder.OpenComponent<MudSnackbarProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<WhereAlertsGo>(1);
            builder.CloseComponent();
        });
    }

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<IComponent> page, string text) => page.FindAll("button").Single(b => b.TextContent.Trim() == text);

    [Fact]
    public void Email_is_on_and_discord_can_be_connected()
    {
        var page = Open();

        Assert.Equal("Where alerts go - Pounce", TitleOf(page.FindComponent<WhereAlertsGo>()));
        Assert.Equal(["Email", "Discord"], page.FindAll("h2").Select(h => h.TextContent));
        Assert.Contains("On. Alerts are emailed to the address you sign in with.", page.Markup);
        Assert.Contains("Not connected.", page.Markup);
        Assert.Single(page.FindAll("button"), b => b.TextContent.Trim() == "Connect Discord");
    }

    [Fact]
    public void Connecting_remembers_a_state_and_goes_to_discord_with_it()
    {
        var page = Open();

        Button(page, "Connect Discord").Click();

        var saved = JSInterop.VerifyInvoke("sessionStorage.setItem").Arguments;
        Assert.Equal(WhereAlertsGo.StateKey, saved[0]);
        var state = Assert.IsType<string>(saved[1]);
        Assert.Equal(32, state.Length);
        Assert.Equal($"https://discord.com/oauth2/authorize?client_id=1&state={state}", Navigation.Uri);
    }

    [Fact]
    public void Discord_says_when_it_is_not_set_up()
    {
        _destinations.Answer = new(true, new(false, null, null));

        var page = Open();

        Assert.Contains("Discord isn’t set up yet", page.Markup);
        Assert.Empty(page.FindAll("button"));
    }

    [Fact]
    public void Connected_discord_can_be_disconnected_and_undone()
    {
        _destinations.Answer = new(true, new(true, "https://discord.com/oauth2/authorize?client_id=1", Channel));
        var page = Open("alerts?discord=connected");
        Assert.Contains(page.FindAll("[role=status]"), status => status.TextContent.Contains("Discord is connected"));

        Button(page, "Disconnect Discord").Click();
        page.WaitForAssertion(() => Button(page, "Connect Discord"));
        Assert.DoesNotContain("Discord is connected", page.Markup);
        page.WaitForAssertion(() => Button(page, "Undo"));
        Button(page, "Undo").Click();

        Assert.Equal([$"disconnect {Channel}", $"undo {Channel}"], _destinations.Calls);
        page.WaitForAssertion(() => Button(page, "Disconnect Discord"));
        // Once to Connect Discord after disconnecting, then back to Disconnect Discord after undoing.
        page.WaitForAssertion(() => JSInterop.VerifyInvoke("Blazor._internal.domWrapper.focus", 2));
    }

    [Fact]
    public void Undo_that_is_too_late_says_so()
    {
        (_destinations.Answer, _destinations.CanUndo) = (new(true, new(true, "https://discord.com/x", Channel)), false);
        var page = Open();

        Button(page, "Disconnect Discord").Click();
        page.WaitForAssertion(() => Button(page, "Undo"));
        Button(page, "Undo").Click();

        page.WaitForAssertion(() => Assert.Contains("Pounce couldn’t undo that. Connect Discord again", page.Markup));
    }

    [Fact]
    public void Problems_are_explained()
    {
        (_destinations.Answer, _destinations.CanDisconnect) = (new(true, new(true, "https://discord.com/x", Channel)), null);
        var page = Open();
        Button(page, "Disconnect Discord").Click();
        Assert.Contains("couldn’t disconnect Discord", page.Find("[role=alert]").TextContent);

        _destinations.Answer = null;
        var failed = Open();
        Assert.Contains("couldn’t load this", failed.Find("[role=alert]").TextContent);
        Assert.NotNull(Button(failed, "Try again"));
    }
}

public class DiscordConnectedTests : WebTest
{
    private readonly FakeDestinations _destinations = new();

    public DiscordConnectedTests()
    {
        Services.AddSingleton<IAlertDestinations>(_destinations);
        JSInterop.Setup<string?>("sessionStorage.getItem", WhereAlertsGo.StateKey).SetResult("abc");
    }

    private IRenderedComponent<DiscordConnected> Return(string query)
    {
        Navigation.NavigateTo($"alerts/discord?{query}");
        return Render<DiscordConnected>();
    }

    [Fact]
    public void Connection_with_the_right_state_is_saved_and_goes_back()
    {
        Return("code=the-code&state=abc");

        Assert.Equal(["connect the-code"], _destinations.Calls);
        Assert.EndsWith("/alerts?discord=connected", Navigation.Uri);
        JSInterop.VerifyInvoke("sessionStorage.removeItem");
    }

    [Theory]
    [InlineData("code=the-code&state=wrong")]
    [InlineData("code=the-code")]
    [InlineData("state=abc")]
    public void Connection_not_started_here_is_refused(string query)
    {
        var page = Return(query);

        Assert.Empty(_destinations.Calls);
        Assert.Contains("couldn’t check this connection came from you", page.Find("[role=alert]").TextContent);
    }

    [Fact]
    public void Cancelling_on_discord_says_nothing_was_connected()
    {
        var page = Return("error=access_denied&state=abc");

        Assert.Empty(_destinations.Calls);
        Assert.Contains("Discord wasn’t connected", page.Find("[role=alert]").TextContent);
    }

    [Theory]
    [InlineData(ConnectResult.Refused, "Discord didn’t accept that connection")]
    [InlineData(ConnectResult.NoAnswer, "Check your connection")]
    public void Failed_connection_is_explained(ConnectResult result, string expected)
    {
        _destinations.Connecting = result;

        var page = Return("code=c&state=abc");

        Assert.Contains(expected, page.Find("[role=alert]").TextContent);
        Assert.Equal("Connecting Discord", page.Find("h1").TextContent);
    }
}
