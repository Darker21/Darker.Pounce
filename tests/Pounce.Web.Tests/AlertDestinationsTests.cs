using Microsoft.AspNetCore.Components;
using MudBlazor;
using Pounce.Web.Alerts;
using Pounce.Web.Pages;

namespace Pounce.Web.Tests;

public sealed class FakeDestinations : IAlertDestinations
{
    public static readonly Guid EmailId = Guid.NewGuid();

    public static readonly AlertDestination Email = new(EmailId, "Email", "Email", true);

    public AlertDestinationList? Answer { get; set; } = With(Email);
    public WatchDestinationChoice? Choice { get; set; } = new((IReadOnlyList<Guid>?)null);
    public ChangeResult Changing { get; set; } = ChangeResult.Saved;

    public static AlertDestinationList With(params AlertDestination[] destinations) =>
        new(destinations, new(true, "https://discord.com/oauth2/authorize?client_id=1", true));

    public async Task<ChangeResult> ChangeAsync(Guid id, string? name = null, bool? isDefault = null)
    {
        Calls.Add($"change {id} {name}{isDefault}");
        await Task.Yield();
        if (Changing == ChangeResult.Saved)
            Answer = Answer! with { Destinations = [.. Answer.Destinations.Select(d => d.Id == id ? d with { Name = name ?? d.Name, IsDefault = isDefault ?? d.IsDefault } : d)] };
        return Changing;
    }

    public Task<WatchDestinationChoice?> ChoiceAsync(Guid watchId) => Task.FromResult(Choice);

    public Task<ChangeResult> ChooseAsync(Guid watchId, IReadOnlyList<Guid>? destinationIds)
    {
        Calls.Add($"choose {(destinationIds is null ? "usual" : string.Join(",", destinationIds))}");
        return Task.FromResult(Changing);
    }

    public TestOutcome Testing { get; set; } = TestOutcome.Sent;

    public Task<TestOutcome> TestAsync(Guid id)
    {
        Calls.Add($"test {id}");
        return Task.FromResult(Testing);
    }
    public ConnectResult Connecting { get; set; } = ConnectResult.Connected;
    public bool? CanDisconnect { get; set; } = true;
    public bool? CanUndo { get; set; } = true;
    public List<string> Calls { get; } = [];
    private AlertDestination? _gone;

    public Task<AlertDestinationList?> ListAsync() => Task.FromResult(Answer);

    public Task<ConnectResult> ConnectDiscordAsync(string code)
    {
        Calls.Add($"connect {code}");
        return Task.FromResult(Connecting);
    }

    public async Task<ConnectResult> PasteWebhookAsync(string address)
    {
        Calls.Add($"paste {address}");
        await Task.Yield();
        if (Connecting == ConnectResult.Connected)
            Answer = Answer! with { Destinations = [.. Answer.Destinations, new(Guid.NewGuid(), "Discord", "Discord", true)] };
        return Connecting;
    }

    public Task<bool?> DisconnectAsync(Guid id)
    {
        Calls.Add($"disconnect {id}");
        if (CanDisconnect is true)
        {
            _gone = Answer!.Destinations.Single(d => d.Id == id);
            Answer = Answer with { Destinations = [.. Answer.Destinations.Where(d => d.Id != id)] };
        }
        return Task.FromResult(CanDisconnect);
    }

    public Task<bool?> UndoDisconnectAsync(Guid id)
    {
        Calls.Add($"undo {id}");
        if (CanUndo is true) Answer = Answer! with { Destinations = [.. Answer.Destinations, _gone!] };
        return Task.FromResult(CanUndo);
    }
}

public class AlertDestinationsTests : WebTest
{
    private static readonly Guid Channel = Guid.NewGuid();
    private static readonly AlertDestination Discord = new(Channel, "Discord", "Discord", true);
    private static readonly AlertDestination Deals = new(Guid.NewGuid(), "Discord", "Deals", false);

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
        Assert.Contains("Pounce emails the address you sign in with.", page.Markup);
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

    [Theory]
    [InlineData(TestOutcome.Sent, "Test sent. Check your email in a minute or so.", "success", true)]
    [InlineData(TestOutcome.TooSoon, "You can send another test a minute after the last one.", "error", true)]
    [InlineData(TestOutcome.Failed, "Pounce couldn’t send the test. Try again in a minute.", "error", true)]
    [InlineData(TestOutcome.NoAnswer, "Check your connection", "error", false)]
    public void Email_test_says_what_happened_and_waits_before_another(TestOutcome result, string expected, string colour, bool waits)
    {
        Destinations.Testing = result;
        var page = Open();

        page.FindAll("button").Single(b => b.TextContent.Trim() == "Send test email").Click();

        Assert.Equal([$"test {FakeDestinations.EmailId}"], Destinations.Calls);
        var said = page.FindAll("[role=status] p").Single(p => p.TextContent.Contains(expected));
        Assert.Contains($"mud-{colour}-text", said.ClassName);
        var button = page.FindAll("button").First();
        Assert.Equal(waits ? "true" : "false", button.GetAttribute("aria-disabled"));
        button.Click();
        Assert.Equal(waits ? 1 : 2, Destinations.Calls.Count);
        Assert.Equal(waits ? "Send again in 60s" : "Send test email", button.TextContent.Trim());
    }

    [Fact]
    public void Test_can_be_sent_again_once_the_wait_is_over()
    {
        var button = Render<TestButton>(p => p
            .Add(b => b.Destination, FakeDestinations.EmailId).Add(b => b.Label, "Send test email").Add(b => b.Name, "email")
            .Add(b => b.CoolDown, TimeSpan.FromSeconds(1)));

        button.Find("button").Click();
        Assert.Equal("Send again in 1s", button.Find("button").TextContent.Trim());

        button.WaitForAssertion(() => Assert.Equal("Send test email", button.Find("button").TextContent.Trim()), TimeSpan.FromSeconds(5));
        Assert.Equal("false", button.Find("button").GetAttribute("aria-disabled"));
    }

    [Fact]
    public void Connected_discord_can_be_tested_and_email_has_no_test_until_it_exists()
    {
        Destinations.Answer = FakeDestinations.With(new AlertDestination(null, "Email", "Email", true), Discord);
        var page = Open();

        Assert.Single(page.FindAll("button"), b => b.TextContent.Trim() == "Send test to Discord").Click();

        Assert.Equal([$"test {Channel}"], Destinations.Calls);
        Assert.Contains(page.FindAll("[role=status]"), status => status.TextContent.Contains("Check your Discord"));
    }

    [Fact]
    public void Discord_says_when_it_is_not_set_up()
    {
        Destinations.Answer = new([FakeDestinations.Email], new(false, null, false));

        var page = Open();

        Assert.Contains("Discord isn’t set up yet", page.Markup);
        Assert.Equal(["Send test email"], page.FindAll("button").Select(b => b.TextContent.Trim()));
    }

    private static void Paste(IRenderedComponent<IComponent> page, string address)
    {
        page.FindComponent<PasteWebhook>().Find("input").Change(address);
        page.FindComponent<PasteWebhook>().Find("form").Submit();
    }

    [Fact]
    public void Pasted_webhook_is_added_and_its_address_is_cleared()
    {
        var page = Open();

        Paste(page, " https://discord.com/api/webhooks/1/mine ");

        page.WaitForAssertion(() => Assert.Contains(page.FindAll("[role=status]"), status => status.TextContent.Contains("Webhook added")));
        Assert.Equal(["paste https://discord.com/api/webhooks/1/mine"], Destinations.Calls);
        Assert.Single(page.FindAll("button"), b => b.TextContent.Trim() == "Disconnect Discord");
        Assert.Equal("", page.FindComponent<PasteWebhook>().Find("input").GetAttribute("value") ?? "");
    }

    [Theory]
    [InlineData(ConnectResult.Refused, "Discord doesn’t recognise that address")]
    [InlineData(ConnectResult.NoAnswer, "Check your connection")]
    public void Webhook_that_was_not_added_is_explained_and_kept(ConnectResult result, string expected)
    {
        Destinations.Connecting = result;
        var page = Open();

        Paste(page, "https://discord.com/api/webhooks/1/typo");

        page.WaitForAssertion(() => Assert.Contains(expected, page.FindComponent<PasteWebhook>().Markup));
        Assert.Equal("https://discord.com/api/webhooks/1/typo", page.FindComponent<PasteWebhook>().Find("input").GetAttribute("value"));
        Assert.DoesNotContain("Webhook added", page.Markup);
    }

    [Fact]
    public void Nothing_is_sent_without_an_address()
    {
        var page = Open();

        Paste(page, "  ");

        Assert.Contains("Paste a webhook address", page.Markup);
        Assert.Empty(Destinations.Calls);
    }

    [Fact]
    public void Webhook_can_be_pasted_without_discords_app()
    {
        Destinations.Answer = new([FakeDestinations.Email], new(false, null, true));

        var page = Open();

        Assert.DoesNotContain("Discord isn’t set up yet", page.Markup);
        Assert.Equal(["Send test email", "Add webhook"], page.FindAll("button").Select(b => b.TextContent.Trim()));
    }

    [Fact]
    public void Connected_discord_can_be_disconnected_and_undone()
    {
        Destinations.Answer = FakeDestinations.With(FakeDestinations.Email, Discord);
        var page = Open("alerts?discord=connected");
        Assert.Contains(page.FindAll("[role=status]"), status => status.TextContent.Contains("Discord is connected"));

        Button(page, "Disconnect Discord").Click();
        page.WaitForAssertion(() => Button(page, "Connect Discord"));
        Assert.DoesNotContain("Discord is connected", page.Markup);
        page.WaitForAssertion(() => Button(page, "Undo"));
        Button(page, "Undo").Click();

        Assert.Equal([$"disconnect {Channel}", $"undo {Channel}"], Destinations.Calls);
        page.WaitForAssertion(() => Button(page, "Disconnect Discord"));
        // Once to Connect Discord after disconnecting, then back to Disconnect Discord after undoing.
        page.WaitForAssertion(() => JSInterop.VerifyInvoke("Blazor._internal.domWrapper.focus", 2));
    }

    [Fact]
    public void Each_channel_has_its_own_controls_and_another_can_be_connected()
    {
        Destinations.Answer = FakeDestinations.With(FakeDestinations.Email, Discord, Deals);
        var page = Open("alerts?discord=connected");

        Assert.Equal(["Discord", "Deals", "Use your own webhook"], page.FindAll("h3").Select(h => h.TextContent));
        Assert.Contains(page.FindAll("[role=status]"), status => status.TextContent.Contains("Another Discord channel is connected"));
        Assert.Equal([true, true, false], page.FindAll("input[type=checkbox]").Select(i => i.HasAttribute("checked")));
        Button(page, "Disconnect Deals").Click();

        page.WaitForAssertion(() => Assert.Equal(["Discord", "Use your own webhook"], page.FindAll("h3").Select(h => h.TextContent)));
        Assert.Equal([$"disconnect {Deals.Id}"], Destinations.Calls);
        Button(page, "Connect another channel").Click();
        Assert.StartsWith("https://discord.com/oauth2/authorize", Navigation.Uri);
    }

    [Fact]
    public void Email_can_be_turned_off_for_all_products()
    {
        var page = Open();

        page.Find("input[type=checkbox]").Change(false);

        page.WaitForAssertion(() => Assert.False(page.Find("input[type=checkbox]").HasAttribute("checked")));
        Assert.Equal([$"change {FakeDestinations.EmailId} False"], Destinations.Calls);
    }

    [Fact]
    public void Switch_goes_back_if_it_could_not_be_saved()
    {
        Destinations.Changing = ChangeResult.NoAnswer;
        var page = Open();

        page.Find("input[type=checkbox]").Change(false);

        page.WaitForAssertion(() => Assert.Contains(page.FindAll("[role=alert]"), a => a.TextContent.Contains("couldn’t save that")));
        Assert.True(page.Find("input[type=checkbox]").HasAttribute("checked"));
    }

    [Fact]
    public void Channel_can_be_renamed()
    {
        Destinations.Answer = FakeDestinations.With(FakeDestinations.Email, Discord);
        var page = Open();

        page.Find("input[type=text]").Change(" ");
        Button(page, "Save name").Click();
        Assert.Contains("Enter a name", page.Markup);
        Assert.Empty(Destinations.Calls);

        page.Find("input[type=text]").Change("Kettles");
        Button(page, "Save name").Click();

        page.WaitForAssertion(() => Assert.Equal("Kettles", page.Find("h3").TextContent));
        Assert.Contains("Name saved", page.Markup);
        Button(page, "Disconnect Kettles");
    }

    [Fact]
    public void Name_already_used_is_explained_and_kept()
    {
        (Destinations.Answer, Destinations.Changing) = (FakeDestinations.With(FakeDestinations.Email, Discord), ChangeResult.Refused);
        var page = Open();

        page.Find("input[type=text]").Change("Deals");
        Button(page, "Save name").Click();

        page.WaitForAssertion(() => Assert.Contains("You already use that name", page.Markup));
        Assert.Equal("Deals", page.Find("input[type=text]").GetAttribute("value"));
    }

    [Fact]
    public void Undo_that_is_too_late_says_so()
    {
        (Destinations.Answer, Destinations.CanUndo) = (FakeDestinations.With(FakeDestinations.Email, Discord), false);
        var page = Open();

        Button(page, "Disconnect Discord").Click();
        page.WaitForAssertion(() => Button(page, "Undo"));
        Button(page, "Undo").Click();

        page.WaitForAssertion(() => Assert.Contains("Pounce couldn’t undo that. Add the channel again", page.Markup));
    }

    [Fact]
    public void Problems_are_explained()
    {
        (Destinations.Answer, Destinations.CanDisconnect) = (FakeDestinations.With(FakeDestinations.Email, Discord), null);
        var page = Open();
        Button(page, "Disconnect Discord").Click();
        Assert.Contains("couldn’t disconnect Discord", page.Find("[role=alert]").TextContent);

        Destinations.Answer = null;
        var failed = Open();
        Assert.Contains("couldn’t load this", failed.Find("[role=alert]").TextContent);
        Assert.NotNull(Button(failed, "Try again"));
    }
}

public class ProductAlertsTests : WebTest
{
    private static readonly AlertDestination Deals = new(Guid.NewGuid(), "Discord", "Deals", false);

    private IRenderedComponent<ProductAlerts> Open()
    {
        return Render<ProductAlerts>(p => p.Add(a => a.WatchId, Guid.NewGuid()));
    }

    public ProductAlertsTests() => Destinations.Answer = FakeDestinations.With(FakeDestinations.Email, Deals);

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<ProductAlerts> page, string text) => page.FindAll("button").Single(b => b.TextContent.Trim() == text);

    [Fact]
    public void Product_starts_with_the_usual_places_and_can_choose_others()
    {
        var page = Open();
        Assert.Contains("Alerts go to Email.", page.Markup);

        page.Find("input[type=checkbox]").Change(false);
        // It starts from what happens now.
        Assert.Equal([false, true, false], page.FindAll("input[type=checkbox]").Select(i => i.HasAttribute("checked")));
        page.FindAll("input[type=checkbox]")[1].Change(false);
        Assert.Contains("only appear under the bell", page.Markup);
        page.FindAll("input[type=checkbox]")[2].Change(true);
        Assert.DoesNotContain("only appear under the bell", page.Markup);
        Button(page, "Save places").Click();

        Assert.Equal([$"choose {Deals.Id}"], Destinations.Calls);
        Assert.Contains("Places saved", page.Find("[role=status]").TextContent);
    }

    [Fact]
    public void Saved_choice_is_shown_and_can_go_back_to_the_usual_places()
    {
        Destinations.Choice = new([]);
        var page = Open();
        Assert.Contains("only appear under the bell", page.Markup);
        Button(page, "Save places").Click();

        page.Find("input[type=checkbox]").Change(true);
        Button(page, "Save places").Click();

        Assert.Equal(["choose ", "choose usual"], Destinations.Calls);
    }

    [Fact]
    public void No_usual_places_means_only_the_bell()
    {
        Destinations.Answer = FakeDestinations.With(Deals);

        Assert.Contains("None are switched on, so alerts only appear under the bell.", Open().Markup);
    }

    [Theory]
    [InlineData(ChangeResult.Refused, "isn’t connected any more")]
    [InlineData(ChangeResult.NoAnswer, "Check your connection")]
    public void Problem_saving_is_explained(ChangeResult result, string expected)
    {
        Destinations.Changing = result;
        var page = Open();

        Button(page, "Save places").Click();

        Assert.Contains(expected, page.Find("[role=status]").TextContent);
    }

    [Fact]
    public void Loading_can_be_tried_again()
    {
        Destinations.Choice = null;
        var page = Open();
        Assert.Contains("couldn’t load this", page.Find("[role=alert]").TextContent);

        Destinations.Choice = new((IReadOnlyList<Guid>?)null);
        Button(page, "Load alert places again").Click();

        Assert.Contains("Alerts go to Email.", page.Markup);
    }
}

public class DiscordConnectedTests : WebTest
{

    public DiscordConnectedTests()
    {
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
        var page = Return("code=the-code&state=abc");

        // The loader stays until the browser has moved on.
        Assert.Equal("Connecting Discord", page.Find("[role=status]").TextContent.Trim());

        Assert.Equal(["connect the-code"], Destinations.Calls);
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

        Assert.Empty(Destinations.Calls);
        Assert.Contains("couldn’t check this connection came from you", page.Find("[role=alert]").TextContent);
    }

    [Fact]
    public void Cancelling_on_discord_says_nothing_was_connected()
    {
        var page = Return("error=access_denied&state=abc");

        Assert.Empty(Destinations.Calls);
        Assert.Contains("Discord wasn’t connected", page.Find("[role=alert]").TextContent);
    }

    [Theory]
    [InlineData(ConnectResult.Refused, "Discord didn’t accept that connection")]
    [InlineData(ConnectResult.NoAnswer, "Check your connection")]
    public void Failed_connection_is_explained(ConnectResult result, string expected)
    {
        Destinations.Connecting = result;

        var page = Return("code=c&state=abc");

        Assert.Contains(expected, page.Find("[role=alert]").TextContent);
        Assert.Equal("Connecting Discord", page.Find("h1").TextContent);
    }
}
