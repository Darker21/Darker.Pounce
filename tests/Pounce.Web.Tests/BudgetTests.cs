using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using Pounce.Web.Budgets;
using Pounce.Web.Login;

namespace Pounce.Web.Tests;

/// <summary>Keeps one budget, and changes it the way the API does.</summary>
public sealed class FakeBudgets : IBudgetService
{
    public BudgetDetails? Answer { get; set; } = new(10, null, null, 2.5m, new(2030, 2, 1), false, [new("Canopy", 40, 1000, 100, new(2030, 2, 1))], []);
    public bool Refused { get; set; }
    public bool CanChange { get; set; } = true;
    public bool? CanUndo { get; set; } = true;
    public Task Wait { get; set; } = Task.CompletedTask;
    public List<string> Calls { get; } = [];
    private BudgetDetails? _before;

    public Task<(BudgetDetails? Budget, bool Refused)> ShowAsync() => Task.FromResult((Refused ? null : Answer, Refused));

    public Task<BudgetChanged?> SetAsync(decimal limit) => ChangeAsync($"set {limit}", Answer! with { Limit = limit });

    public Task<BudgetChanged?> PauseAsync(bool paused) => ChangeAsync($"pause {paused}", Answer! with { Paused = paused });

    public Task<bool?> UndoAsync(Guid change)
    {
        Calls.Add("undo");
        if (CanUndo is true) Answer = _before;
        return Task.FromResult(CanUndo);
    }

    private async Task<BudgetChanged?> ChangeAsync(string call, BudgetDetails after)
    {
        Calls.Add(call);
        await Wait;
        if (!CanChange) return null;
        if (after == Answer) return new(null);
        (_before, Answer) = (Answer, after);
        return new(Guid.NewGuid());
    }
}

public class BudgetTests : WebTest
{
    private static readonly DateTimeOffset When = new(2030, 1, 5, 12, 30, 0, TimeSpan.Zero);

    private IRenderedComponent<IComponent> Open()
    {
        Navigation.NavigateTo("budget");
        return Render(builder =>
        {
            builder.OpenComponent<MudPopoverProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<MudSnackbarProvider>(1);
            builder.CloseComponent();
            builder.OpenComponent<MudDialogProvider>(2);
            builder.CloseComponent();
            builder.OpenComponent<Pages.Budget>(3);
            builder.CloseComponent();
        });
    }

    private static void Press(IRenderedComponent<IComponent> page, string button) =>
        page.WaitForElements("button").Single(b => b.TextContent.Trim() == button).Click();

    private static void Type(IRenderedComponent<IComponent> page, string limit)
    {
        page.Find("input").Input(limit);
        page.Find("form").Submit();
    }

    private int Focused() => JSInterop.Invocations.Count(call => call.Identifier == "Blazor._internal.domWrapper.focus");

    private static void Pause(IRenderedComponent<IComponent> page)
    {
        Press(page, "Pause paid checks");
        Press(page, "Pause checks");
    }

    [Theory]
    [InlineData("25", "Raise the budget to £25.00?", "up to £25.00 a month, instead of £10.00")]
    [InlineData("5", "Lower the budget to £5.00?", "stop for the rest of the month once £5.00 is spent")]
    [InlineData("2", "Lower the budget to £2.00?", "£2.50 is already spent this month, so checks that cost money stop at once")]
    public void Changing_it_asks_first_and_cancel_changes_nothing(string limit, string title, string text)
    {
        var page = Open();

        Type(page, limit);

        var dialog = page.WaitForElement("[role=dialog]").TextContent;
        Assert.Contains(title, dialog);
        Assert.Contains(text, dialog);
        Press(page, "Cancel");
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[role=dialog]")));
        Assert.Empty(Budgets.Calls);
    }

    [Fact]
    public void Pausing_asks_first_and_says_who_it_affects()
    {
        var page = Open();

        Press(page, "Pause paid checks");

        Assert.Contains("Nobody’s products are checked from Canopy until you resume", page.WaitForElement("[role=dialog]").TextContent);
        Press(page, "Cancel");
        Assert.Empty(Budgets.Calls);
    }

    [Fact]
    public void Shows_what_is_spent_and_left_and_each_sources_requests()
    {
        var page = Open();

        Assert.Equal("Budget", page.Find("h1").TextContent);
        Assert.Contains("£2.50 spent of £10.00", page.Markup.Replace("<span class=\"pounce-price pounce-strong\">", "").Replace("<span class=\"pounce-price\">", "").Replace("</span>", ""));
        Assert.Contains("£7.50", page.Markup);
        Assert.Contains("Starts again on 1 February", page.Markup);
        Assert.Contains("40 of 1,000 requests used", page.Markup);
        Assert.Contains("60 free ones left", page.Markup);
        Assert.Contains("Changes to the budget will appear here", page.Markup);
        Assert.Equal("25", page.Find("[role=progressbar]").GetAttribute("aria-valuenow"));
        Assert.Empty(page.FindAll("[role=status] .mud-alert"));
    }

    [Theory]
    [InlineData(7.99, 10, null)]
    [InlineData(8, 10, "The budget is nearly used up")]
    [InlineData(10, 10, "The budget is used up. Checks that cost money stop until 1 February, or until you raise it.")]
    [InlineData(12, 10, "The budget is used up")]
    [InlineData(0, 0, "The budget is used up")]
    public void Warns_in_words_as_it_runs_out(double spent, double limit, string? warning)
    {
        Budgets.Answer = Budgets.Answer! with { Spent = (decimal)spent, Limit = (decimal)limit };

        var warnings = Open().FindAll("[role=status] .mud-alert");

        if (warning is null) Assert.Empty(warnings);
        else Assert.Contains(warning, Assert.Single(warnings).TextContent);
    }

    [Fact]
    public void Source_without_a_limit_or_free_requests_says_so()
    {
        Budgets.Answer = Budgets.Answer! with { Sources = [new("Other", 1200, null, 100, new(2030, 2, 14))] };

        var page = Open();

        Assert.Contains("1,200 requests used", page.Markup);
        Assert.Contains("No free ones left. Starts again on 14 February.", page.Markup);
    }

    [Fact]
    public void Saving_changes_the_budget_and_can_be_undone()
    {
        var page = Open();

        Type(page, "25.5");
        Press(page, "Raise budget");

        page.WaitForAssertion(() => Assert.Contains("Budget changed to £25.50", page.Markup));
        // The dialog moves focus too, so only count what Undo does.
        var before = Focused();
        Press(page, "Undo");
        page.WaitForAssertion(() => Assert.Equal("10", page.Find("input").GetAttribute("value")));
        page.WaitForAssertion(() => Assert.Equal(before + 1, Focused()));
        Assert.Equal(["set 25.5", "undo"], Budgets.Calls);
    }

    [Fact]
    public void Higher_budget_says_when_it_starts()
    {
        Budgets.Answer = Budgets.Answer! with { NextLimit = 25, NextLimitStartsAt = When };

        var page = Open();

        Assert.Contains($"at {When.ToLocalTime():HH:mm:ss}", page.Markup);
        Assert.Equal("25", page.Find("input").GetAttribute("value"));
    }

    [Theory]
    [InlineData("", "Enter an amount from £0 to £100")]
    [InlineData("-1", "Enter an amount from £0 to £100")]
    [InlineData("100.01", "Enter an amount from £0 to £100")]
    [InlineData("5.001", "Enter pounds and pence, such as 12.50")]
    public void Unlikely_budgets_are_explained_and_not_sent(string limit, string problem)
    {
        var page = Open();

        Type(page, limit);

        Assert.Contains(problem, page.Markup);
        Assert.Empty(Budgets.Calls);
    }

    [Fact]
    public void Same_budget_again_offers_no_undo()
    {
        var page = Open();

        Type(page, "10");

        page.WaitForAssertion(() => Assert.Contains("That’s already the budget", page.Markup));
        Assert.Empty(Budgets.Calls);
        Assert.DoesNotContain(page.FindAll("button"), button => button.TextContent.Trim() == "Undo");
    }

    [Fact]
    public void Pausing_says_so_keeps_what_was_typed_and_can_be_undone_or_resumed()
    {
        var page = Open();
        Assert.Contains("every check and search from Canopy, including free ones", page.Markup);
        page.Find("input").Input("33");

        Pause(page);

        page.WaitForAssertion(() => Assert.Contains("Paid checks are paused", page.Markup));
        Assert.Equal("33", page.Find("input").GetAttribute("value"));
        Press(page, "Undo");
        page.WaitForAssertion(() => Assert.DoesNotContain("Paid checks are paused", page.Markup));

        Pause(page);
        Press(page, "Resume paid checks");
        Press(page, "Resume checks");
        page.WaitForAssertion(() => Assert.Contains("Paid checks resumed", page.Markup));
        Assert.Equal(["pause True", "undo", "pause True", "pause False"], Budgets.Calls);
    }

    [Fact]
    public async Task Pressing_twice_quickly_only_asks_once()
    {
        var answer = new TaskCompletionSource();
        Budgets.Wait = answer.Task;
        var page = Open();

        Pause(page);
        Pause(page);
        await page.InvokeAsync(answer.SetResult);

        Assert.Equal(["pause True"], Budgets.Calls);
    }

    [Theory]
    [InlineData(false, "It’s too late to undo that")]
    [InlineData(null, "Pounce couldn’t undo that")]
    public void Undo_that_fails_says_why(bool? answer, string expected)
    {
        Budgets.CanUndo = answer;
        var page = Open();

        Pause(page);
        Press(page, "Undo");

        page.WaitForAssertion(() => Assert.Contains(expected, page.Markup));
    }

    [Fact]
    public void Change_that_fails_says_what_to_do()
    {
        Budgets.CanChange = false;
        var page = Open();

        Type(page, "20");
        Press(page, "Raise budget");

        page.WaitForAssertion(() => Assert.Contains("Pounce couldn’t save that", page.Find("[role=alert]").TextContent));
        Assert.Equal("20", page.Find("input").GetAttribute("value"));
    }

    [Fact]
    public void History_says_what_changed_who_by_and_when()
    {
        Budgets.Answer = Budgets.Answer! with
        {
            History =
            [
                new(Guid.NewGuid(), When, true, 20, 10, false, false, true),
                new(Guid.NewGuid(), When, true, 10, 20, false, false, false),
                new(Guid.NewGuid(), When, false, 10, 10, true, false, false),
                new(Guid.NewGuid(), When, false, 10, 10, false, true, false),
            ],
        };

        var rows = Open().FindAll("tbody tr").Select(row => string.Join("|", row.QuerySelectorAll("td").Select(cell => cell.TextContent.Trim()))).ToList();

        var when = When.ToLocalTime().ToString("d MMMM yyyy 'at' HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(
            [
                $"Budget lowered from £20.00 to £10.00 by Undo|You|{when}", $"Budget raised from £10.00 to £20.00|You|{when}",
                $"Paid checks resumed|Another Owner|{when}", $"Paid checks paused|Another Owner|{when}",
            ], rows);
    }

    [Fact]
    public void Anyone_else_is_told_it_is_for_owners()
    {
        Budgets.Refused = true;

        var page = Open();

        Assert.Contains("Only Owners can see the budget", page.Find("[role=alert]").TextContent);
        Assert.Empty(page.FindAll("form"));
    }

    [Fact]
    public void Budget_that_cannot_be_loaded_can_be_tried_again()
    {
        var answer = Budgets.Answer;
        Budgets.Answer = null;
        var page = Open();
        Assert.Contains("Pounce couldn’t load the budget", page.Find("[role=alert]").TextContent);

        Budgets.Answer = answer;
        Press(page, "Try again");

        page.WaitForAssertion(() => Assert.Contains("This month", page.Markup));
        Assert.DoesNotContain("couldn’t load", page.Markup);
    }

    [Theory]
    [InlineData("Owner", true)]
    [InlineData("Admin", false)]
    [InlineData("Member", false)]
    public void Only_owners_have_a_link_to_it(string role, bool shown)
    {
        var popovers = Render<MudPopoverProvider>();
        var menu = Render<AccountMenu>(parameters => parameters.Add(m => m.Email, "me@pounce.example").Add(m => m.Role, role));

        menu.Find("button[aria-label='Your account']").Click();

        popovers.WaitForAssertion(() => Assert.NotEmpty(popovers.FindAll("a[href=alerts]")));
        Assert.Equal(shown, popovers.FindAll("a[href=budget]").Count == 1);
    }
}

public class BudgetServiceTests
{
    private sealed class FakeApi(HttpStatusCode status, object? body) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add($"{request.Method} {request.RequestUri!.PathAndQuery} {(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken))}".TrimEnd());
            return new HttpResponseMessage(status) { Content = body is null ? new StringContent("<html>") : JsonContent.Create(body) };
        }
    }

    private static (BudgetService Client, FakeApi Api) Make(HttpStatusCode status, object? body = null)
    {
        var api = new FakeApi(status, body);
        return (new BudgetService(new HttpClient(api) { BaseAddress = new Uri("https://pounce.example/") }), api);
    }

    [Fact]
    public async Task Budget_comes_from_the_api()
    {
        var (client, api) = Make(HttpStatusCode.OK, new FakeBudgets().Answer);

        var (budget, refused) = await client.ShowAsync();

        Assert.Equal((10m, 2.5m, false), (budget!.Limit, budget.Spent, refused));
        Assert.Equal(["GET /api/budget"], api.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, true)]
    [InlineData(HttpStatusCode.InternalServerError, false)]
    public async Task Being_refused_is_different_from_a_problem(HttpStatusCode status, bool refused)
    {
        var (budget, wasRefused) = await Make(status).Client.ShowAsync();

        Assert.Null(budget);
        Assert.Equal(refused, wasRefused);
    }

    [Fact]
    public async Task Changes_are_sent_and_say_how_to_undo_them()
    {
        var undo = Guid.NewGuid();
        var (client, api) = Make(HttpStatusCode.OK, new BudgetChanged(undo));

        Assert.Equal(undo, (await client.SetAsync(12.5m))!.UndoId);
        Assert.Equal(undo, (await client.PauseAsync(true))!.UndoId);
        Assert.Equal(["PUT /api/budget {\"limit\":12.5}", "POST /api/budget/pause {\"paused\":true}"], api.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Unclear_answer_is_not_taken_as_saved(HttpStatusCode status) => Assert.Null(await Make(status).Client.SetAsync(5));

    [Theory]
    [InlineData(HttpStatusCode.NoContent, true)]
    [InlineData(HttpStatusCode.Conflict, false)]
    [InlineData(HttpStatusCode.NotFound, false)]
    [InlineData(HttpStatusCode.InternalServerError, null)]
    public async Task Undo_says_whether_it_worked(HttpStatusCode status, bool? expected)
    {
        var id = Guid.NewGuid();
        var (client, api) = Make(status);

        Assert.Equal(expected, await client.UndoAsync(id));
        Assert.Equal([$"POST /api/budget/changes/{id}/undo"], api.Requests);
    }
}
