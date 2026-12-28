using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using Pounce.Web.Layout;
using Pounce.Web.Pages;
using Pounce.Web.Products;

namespace Pounce.Web.Tests;

public class AddProductsTests : WebTest
{
    private const string Saved = "pounce-products-person-1";
    private static readonly Guid Shop = Guid.NewGuid();
    private static readonly Guid SavedRequest = Guid.NewGuid();
    private static readonly Match Boxed = new("1", "Ryzen boxed", 302.26m, new Uri("https://shop.example/1"));
    private static readonly Match Tray = new("2", "Ryzen tray", null, null);

    private sealed class FakeSearch : IProductSearch
    {
        public List<string> Asked { get; } = [];
        public Func<Task<IReadOnlyList<ShopResults>?>> Answer { get; set; } = () => Found(Boxed, Tray);

        public Task<IReadOnlyList<ShopResults>?> SearchAsync(string query)
        {
            Asked.Add(query);
            return Answer();
        }
    }

    private readonly FakeSearch _search = new();

    public AddProductsTests()
    {
        Services.AddSingleton<IProductSearch>(_search);
        Services.AddScoped<DraftStore>();
        AddAuthorization().SetAuthorized("me@pounce.example").SetClaims(new Claim("sub", "person-1"));
    }

    private static Task<IReadOnlyList<ShopResults>?> Found(params Match[] matches) =>
        Task.FromResult<IReadOnlyList<ShopResults>?>([new(Shop, "Amazon", null, matches)]);

    private static ProductDraft Draft(string name) => new(Guid.NewGuid(), name, 250, [new(Shop, "Amazon", Boxed with { ExternalId = name })]);

    /// <summary>The page, with the places dialogs and toasts appear.</summary>
    private IRenderedComponent<IComponent> Open(params ProductDraft[] saved)
    {
        JSInterop.Setup<string?>("sessionStorage.getItem", Saved).SetResult(saved.Length == 0 ? null : JsonSerializer.Serialize(new DraftList(SavedRequest, [.. saved])));
        return Render(builder =>
        {
            builder.OpenComponent<MudPopoverProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<MudDialogProvider>(1);
            builder.CloseComponent();
            builder.OpenComponent<MudSnackbarProvider>(2);
            builder.CloseComponent();
            builder.OpenComponent<AddProducts>(3);
            builder.CloseComponent();
        });
    }

    private static void Click(IRenderedComponent<IComponent> page, string button) =>
        page.FindAll("button").Single(b => b.TextContent.Trim() == button || b.GetAttribute("aria-label") == button).Click();

    private static AngleSharp.Dom.IElement Field(IRenderedComponent<IComponent> page, string label)
    {
        var id = page.FindAll("label").Single(l => l.TextContent.Trim() == label).GetAttribute("for");
        return page.Find($"[id='{id}']");
    }

    private static void SearchFor(IRenderedComponent<IComponent> page, string text)
    {
        Field(page, "Product to find").Input(text);
        page.Find("form").Submit();
    }

    private static string[] Products(IRenderedComponent<IComponent> page) =>
        [.. page.FindAll("tbody tr td:first-child").Select(cell => cell.TextContent.Trim())];

    private List<ProductDraft> LastSaved() => JsonSerializer.Deserialize<DraftList>(
        (string)JSInterop.Invocations["sessionStorage.setItem"].Last(call => (string?)call.Arguments[0] == Saved).Arguments[1]!)!.Products;

    [Fact]
    public void Product_can_be_found_confirmed_and_added()
    {
        var page = Open();
        Assert.Equal("Add products", Assert.Single(page.FindAll("h1")).TextContent);

        Click(page, "Add product");
        SearchFor(page, " ryzen ");
        Assert.Contains("2 matches", page.Markup);
        Assert.Contains("£302.26", page.Markup);
        Assert.Contains("Price unknown", page.Markup);
        page.FindAll("input[type=checkbox]")[0].Change(true);
        Field(page, "Target price").Change("279.999");
        Click(page, "Add to list");

        page.WaitForAssertion(() => Assert.Equal(["ryzen"], Products(page)));
        Assert.Contains("£280.00", page.Markup);
        Assert.Equal(["ryzen"], _search.Asked);
        var saved = Assert.Single(LastSaved());
        Assert.Equal(("ryzen", 280m), (saved.Name, saved.TargetPrice));
        Assert.Equal([new ChosenMatch(Shop, "Amazon", Boxed)], saved.Matches);
    }

    [Fact]
    public void Match_they_already_watch_links_to_it_and_cannot_be_ticked()
    {
        var watch = new WatchedAs(Guid.NewGuid(), "My Ryzen");
        _search.Answer = () => Found(Boxed with { Watched = watch }, Tray);
        var page = Open();
        Click(page, "Add product");

        SearchFor(page, "ryzen");

        Assert.Contains("You already watch this as", page.Markup);
        var link = page.FindAll("a").Single(a => a.TextContent.Trim() == "My Ryzen");
        // A new tab, because leaving this one would close the dialog.
        Assert.Equal(($"products/{watch.Id}", "_blank"), (link.GetAttribute("href"), link.GetAttribute("target")));
        Assert.Contains("Ryzen tray", Assert.Single(page.FindAll(".mud-checkbox")).TextContent);
    }

    [Fact]
    public void Expired_match_links_to_where_it_can_be_renewed()
    {
        _search.Answer = () => Found(Boxed with { Watched = new WatchedAs(Guid.NewGuid(), "My Ryzen", Expired: true) });
        var page = Open();
        Click(page, "Add product");

        SearchFor(page, "ryzen");

        Assert.Contains("This has expired. You can renew it at", page.Markup);
        Assert.Empty(page.FindAll(".mud-checkbox"));
    }

    private const string Unfinished = "pounce-unfinished-person-1";

    /// <summary>Leaves the page part way through, as View does in some browsers, then opens it again.</summary>
    private async Task<IRenderedComponent<IComponent>> LeaveAndComeBack(params ProductDraft[] saved)
    {
        await DisposeComponentsAsync();
        var kept = (string)JSInterop.Invocations["sessionStorage.setItem"].Last(call => (string?)call.Arguments[0] == Unfinished).Arguments[1]!;
        var storage = JSInterop.Setup<string?>("sessionStorage.getItem", Unfinished);
        var page = Open(saved);
        // A real browser never answers before the page is drawn.
        storage.SetResult(kept);
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[role=dialog]")));
        return page;
    }

    [Fact]
    public async Task Coming_back_part_way_through_does_not_need_another_search()
    {
        var first = Open();
        Click(first, "Add product");
        SearchFor(first, "ryzen");
        first.FindAll("input[type=checkbox]")[0].Change(true);
        Field(first, "Name in your watch list").Change("Processor");
        Field(first, "Target price").Change("280");

        var page = await LeaveAndComeBack(Draft("Kettle"));

        Assert.Contains("2 matches", page.Markup);
        Assert.Equal(["Kettle"], Products(page));
        Click(page, "Add to list");
        page.WaitForAssertion(() => Assert.Equal(["Kettle", "Processor"], Products(page)));
        Assert.Equal([new ChosenMatch(Shop, "Amazon", Boxed)], LastSaved()[1].Matches);
        Assert.Equal(280, LastSaved()[1].TargetPrice);
        Assert.Equal(["ryzen"], _search.Asked);
    }

    [Fact]
    public async Task Coming_back_to_an_edit_still_changes_the_same_product()
    {
        var kettle = Draft("Kettle");
        var first = Open(kettle);
        Click(first, "Edit Kettle");
        Field(first, "Name in your watch list").Change("Blue kettle");

        var page = await LeaveAndComeBack(kettle);
        Click(page, "Save changes");

        page.WaitForAssertion(() => Assert.Equal(["Blue kettle"], Products(page)));
        Assert.Equal(kettle.ClientId, Assert.Single(LastSaved()).ClientId);
    }

    [Theory]
    [InlineData("Cancel")]
    [InlineData("Add to list")]
    public void Finished_product_is_not_opened_again(string button)
    {
        var page = Open();
        Click(page, "Add product");
        SearchFor(page, "ryzen");
        page.FindAll("input[type=checkbox]")[0].Change(true);
        Field(page, "Target price").Change("280");

        Click(page, button);

        page.WaitForAssertion(() => Assert.Equal(("sessionStorage.removeItem", Unfinished), JSInterop.Invocations
            .Where(call => call.Arguments.FirstOrDefault() is Unfinished).Select(call => (call.Identifier, Unfinished)).Last()));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    public void Unreadable_unfinished_product_is_ignored(string saved)
    {
        JSInterop.Setup<string?>("sessionStorage.getItem", Unfinished).SetResult(saved);

        Assert.DoesNotContain("Product to find", Open().Markup);
    }

    [Fact]
    public void Missing_details_are_explained_and_nothing_is_added()
    {
        var page = Open();
        Click(page, "Add product");

        Click(page, "Add to list");

        Assert.Contains("Search, then tick at least one match", page.Markup);
        Assert.Contains("Enter a name", page.Markup);
        Assert.Contains("Enter a price above £0", page.Markup);
        Assert.Empty(Products(page));
    }

    [Fact]
    public void Short_text_does_not_use_a_search()
    {
        var page = Open();
        Click(page, "Add product");

        SearchFor(page, " ab ");

        Assert.Contains("Enter at least 3 characters", page.Markup);
        Assert.Empty(_search.Asked);
    }

    [Fact]
    public void Pressing_enter_twice_uses_one_search()
    {
        var answer = new TaskCompletionSource<IReadOnlyList<ShopResults>?>();
        _search.Answer = () => answer.Task;
        var page = Open();
        Click(page, "Add product");

        SearchFor(page, "ryzen");
        Assert.Contains(page.FindAll("[role=status]"), status => status.TextContent.Trim() == "Searching shops");
        page.Find("form").Submit();

        Assert.Single(_search.Asked);
    }

    [Fact]
    public void Problems_with_a_search_are_explained()
    {
        var page = Open();
        Click(page, "Add product");

        _search.Answer = () => Task.FromResult<IReadOnlyList<ShopResults>?>(null);
        SearchFor(page, "ryzen");
        Assert.Contains("Pounce can’t reach its server", page.Markup);

        _search.Answer = () => Task.FromResult<IReadOnlyList<ShopResults>?>([new(Shop, "Amazon", "This shop isn’t answering", [])]);
        SearchFor(page, "ryzen");
        Assert.Contains("This shop isn’t answering.", page.Markup);
        Assert.DoesNotContain("Pounce can’t reach its server", page.Markup);
        Assert.DoesNotContain("Nothing found here", page.Markup);

        _search.Answer = () => Found();
        SearchFor(page, "ryzen");
        Assert.Contains("Nothing found here", page.Markup);
    }

    [Fact]
    public void Match_chosen_earlier_stays_in_view_after_another_search()
    {
        var page = Open(new ProductDraft(Guid.NewGuid(), "Processor", 250, [new(Shop, "Amazon", Boxed)]));
        Click(page, "Edit Processor");
        Assert.Contains("Already chosen", page.Markup);

        _search.Answer = () => Found(Tray);
        SearchFor(page, "ryzen tray");
        Assert.Contains("Already chosen", page.Markup);
        Assert.Equal([true, false], page.FindAll("input[type=checkbox]").Select(box => box.HasAttribute("checked")));

        _search.Answer = () => Found(Boxed with { Price = 299 }, Tray);
        SearchFor(page, "ryzen");
        Assert.DoesNotContain("Already chosen", page.Markup);
        Assert.Equal([true, false], page.FindAll("input[type=checkbox]").Select(box => box.HasAttribute("checked")));
    }

    [Fact]
    public void Editing_changes_the_same_row()
    {
        var first = Draft("First");
        var page = Open(first, Draft("Second"));
        Assert.Equal(["First", "Second"], Products(page));

        Click(page, "Edit First");
        Field(page, "Name in your watch list").Change("Renamed");
        Click(page, "Save changes");

        page.WaitForAssertion(() => Assert.Equal(["Renamed", "Second"], Products(page)));
        Assert.Equal(first.ClientId, LastSaved()[0].ClientId);
    }

    [Fact]
    public void Removed_product_can_be_put_back_where_it_was()
    {
        var page = Open(Draft("First"), Draft("Second"));

        Click(page, "Remove First");
        Assert.Equal(["Second"], Products(page));
        Assert.Equal("Second", Assert.Single(LastSaved()).Name);
        Assert.Contains("First removed", page.Markup);

        Click(page, "Undo");
        page.WaitForAssertion(() => Assert.Equal(["First", "Second"], Products(page)));
        Assert.Equal(["First", "Second"], LastSaved().Select(product => product.Name));
    }

    [Fact]
    public void Whole_list_is_saved_and_then_cleared()
    {
        var page = Open(Draft("First"), Draft("Second"));

        Click(page, "Add to watch list");

        Assert.Equal(["First", "Second"], Assert.Single(Watches.Sent).Names);
        Assert.Empty(Products(page));
        Assert.Empty(LastSaved());
        Assert.Contains("2 products added to your watch list", page.Markup);
        Assert.Equal("http://localhost/", Navigation.Uri);
        Assert.DoesNotContain(page.FindAll("button"), button => button.TextContent.Trim() == "Add to watch list");
    }

    [Fact]
    public void Problem_is_shown_on_its_row_and_nothing_is_lost()
    {
        Watches.Answer = sent => new Dictionary<string, string[]> { [sent[1].ClientId.ToString()] = ["You already watch this as “Old one”"] };
        var page = Open(Draft("First"), Draft("Second"));

        Click(page, "Add to watch list");

        var rows = page.FindAll("tbody tr");
        Assert.DoesNotContain("You already watch this", rows[0].TextContent);
        Assert.Contains("You already watch this as “Old one”", rows[1].TextContent);
        Assert.Contains("Nothing was added yet", page.Find("[role=alert]").TextContent);

        Click(page, "Remove Second");
        Assert.DoesNotContain("You already watch this", page.Markup);
        Assert.DoesNotContain("Nothing was added yet", page.Markup);
    }

    [Fact]
    public void Problem_with_the_whole_request_is_shown_above_the_list()
    {
        Watches.Answer = _ => new Dictionary<string, string[]> { ["products"] = ["Add between 1 and 25 products at a time"] };
        var page = Open(Draft("First"));

        Click(page, "Add to watch list");

        Assert.Contains("Nothing was added. Add between 1 and 25 products at a time.", page.Markup);
        Assert.Equal(["First"], Products(page));
    }

    [Fact]
    public void Lost_answer_can_be_tried_again_safely_but_a_changed_list_is_a_new_request()
    {
        Watches.Answer = _ => null;
        var page = Open(Draft("First"), Draft("Second"));

        Click(page, "Add to watch list");
        Assert.Contains("Nothing will be added twice", page.Markup);
        Assert.Equal(["First", "Second"], Products(page));
        Click(page, "Add to watch list");
        Click(page, "Remove Second");
        Click(page, "Add to watch list");

        Assert.Equal([SavedRequest, SavedRequest], Watches.Sent.Take(2).Select(sent => sent.RequestId));
        Assert.NotEqual(SavedRequest, Watches.Sent[2].RequestId);
    }

    [Fact]
    public void Match_already_in_the_list_is_refused()
    {
        _search.Answer = () => Found(Boxed with { ExternalId = "First" });
        var page = Open(Draft("First"));

        Click(page, "Add product");
        SearchFor(page, "ryzen");
        page.Find("input[type=checkbox]").Change(true);
        Field(page, "Target price").Change("280");
        Click(page, "Add to list");

        Assert.Contains("“First” in your list has the same match", page.Markup);
        Assert.Equal(["First"], Products(page));
    }

    [Fact]
    public void Full_list_cannot_grow()
    {
        var page = Open([.. Enumerable.Range(1, 25).Select(i => Draft($"Product {i}"))]);

        Assert.True(page.FindAll("button").Single(button => button.TextContent.Trim() == "Add product").HasAttribute("disabled"));
        Assert.Contains("That’s the most you can add at once", page.Markup);
    }

    [Fact]
    public void Unreadable_saved_products_start_an_empty_list()
    {
        JSInterop.Setup<string?>("sessionStorage.getItem", Saved).SetResult("not json");

        Assert.Empty(Products(Render<AddProducts>(page => page.AddCascadingValue(Task.FromResult(
            new Microsoft.AspNetCore.Components.Authorization.AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "person-1")]))))))));
    }

    [Fact]
    public async Task Search_asks_the_api_and_reads_its_answer()
    {
        var api = new FakeApi(async request =>
        {
            Assert.Equal((HttpMethod.Post, "https://pounce.example/api/products/search"), (request.Method, request.RequestUri!.ToString()));
            Assert.Equal("""{"query":"ryzen"}""", await request.Content!.ReadAsStringAsync());
            return new HttpResponseMessage { Content = JsonContent.Create(new[] { new ShopResults(Shop, "Amazon", null, [Boxed]) }) };
        });

        var shop = Assert.Single((await Ask(api))!);

        Assert.Equal((Shop, "Amazon"), (shop.ShopId, shop.Shop));
        Assert.Equal([Boxed], shop.Matches);
    }

    [Fact]
    public async Task Search_that_fails_gives_no_answer()
    {
        Assert.Null(await Ask(new FakeApi(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)))));
        Assert.Null(await Ask(new FakeApi(_ => throw new HttpRequestException("offline"))));
    }

    [Fact]
    public async Task Expired_login_goes_back_to_sign_in()
    {
        var expired = new AccessTokenResult(AccessTokenResultStatus.RequiresRedirect, new AccessToken(), "authentication/login",
            new InteractiveRequestOptions { Interaction = InteractionType.GetToken, ReturnUrl = "http://localhost/add" });

        Assert.Null(await Ask(new FakeApi(_ => throw new AccessTokenNotAvailableException(Navigation, expired, []))));

        AssertSentTo("authentication/login", InteractionType.GetToken);
    }

    [Fact]
    public void Cancelling_an_edit_changes_nothing()
    {
        var page = Open(Draft("First"));

        Click(page, "Edit First");
        Field(page, "Name in your watch list").Change("Renamed");
        Click(page, "Cancel");

        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[role=dialog]")));
        Assert.Equal(["First"], Products(page));
        Assert.DoesNotContain(JSInterop.Invocations["sessionStorage.setItem"], call => (string?)call.Arguments[0] == Saved);
    }

    [Fact]
    public void Unticked_match_is_no_longer_chosen()
    {
        var page = Open(Draft("First"));

        Click(page, "Edit First");
        page.Find("input[type=checkbox]").Change(false);
        Click(page, "Save changes");

        Assert.Contains("Search, then tick at least one match", page.Markup);
    }

    [Fact]
    public void Undo_toast_says_when_keyboard_focus_enters_and_leaves()
    {
        var focus = new List<bool>();
        var toast = Render<UndoToast>(t => t.Add(u => u.Message, "First removed").Add(u => u.OnFocus, focus.Add));

        toast.Find("button").FocusIn();
        toast.Find("button").FocusOut();

        Assert.Equal([true, false], focus);
    }

    [Fact]
    public async Task Products_are_sent_to_the_api()
    {
        var (request, product) = (Guid.NewGuid(), Draft("First"));
        string? sent = null;

        var problems = await Add(new FakeApi(async message =>
        {
            Assert.Equal((HttpMethod.Post, "https://pounce.example/api/product-watches"), (message.Method, message.RequestUri!.ToString()));
            sent = await message.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }), request, product);

        Assert.Empty(problems!);
        Assert.Equal(
            $$"""{"requestId":"{{request}}","products":[{"clientId":"{{product.ClientId}}","name":"First","targetPrice":250,"listings":[{"shopId":"{{Shop}}","externalId":"First"}]}]}""",
            sent);
    }

    [Fact]
    public async Task Refusal_says_what_to_fix_and_anything_unclear_gives_no_answer()
    {
        var refused = await Add(Answering(HttpStatusCode.BadRequest, """{"title":"One or more validation errors occurred.","errors":{"abc":["Enter a name"]}}"""));
        Assert.Equal(["Enter a name"], Assert.Single(refused!).Value);

        // Without a reason, this mustn't look like it was saved.
        Assert.Null(await Add(Answering(HttpStatusCode.BadRequest, "{}")));
        Assert.Null(await Add(Answering(HttpStatusCode.InternalServerError, "{}")));
        Assert.Null(await Add(new FakeApi(_ => throw new HttpRequestException("offline"))));

        static FakeApi Answering(HttpStatusCode status, string body) =>
            new(_ => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") }));
    }

    [Fact]
    public async Task Expired_login_while_saving_goes_back_to_sign_in()
    {
        var expired = new AccessTokenResult(AccessTokenResultStatus.RequiresRedirect, new AccessToken(), "authentication/login",
            new InteractiveRequestOptions { Interaction = InteractionType.GetToken, ReturnUrl = "http://localhost/add" });

        Assert.Null(await Add(new FakeApi(_ => throw new AccessTokenNotAvailableException(Navigation, expired, []))));

        AssertSentTo("authentication/login", InteractionType.GetToken);
    }

    private static Task<IReadOnlyDictionary<string, string[]>?> Add(FakeApi api, Guid? request = null, params ProductDraft[] products) =>
        new ProductWatches(new HttpClient(api) { BaseAddress = new Uri("https://pounce.example/") }).AddAsync(request ?? Guid.NewGuid(), products);

    private static Task<IReadOnlyList<ShopResults>?> Ask(FakeApi api) =>
        new ProductSearch(new HttpClient(api) { BaseAddress = new Uri("https://pounce.example/") }).SearchAsync("ryzen");

    private sealed class FakeApi(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => answer(request);
    }
}
