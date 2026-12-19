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

    private static ProductDraft Draft(string name) => new(Guid.NewGuid(), name, 250, [new(Shop, "Amazon", Boxed)]);

    /// <summary>The page, with the places dialogs and toasts appear.</summary>
    private IRenderedComponent<IComponent> Open(params ProductDraft[] saved)
    {
        JSInterop.Setup<string?>("sessionStorage.getItem", Saved).SetResult(saved.Length == 0 ? null : JsonSerializer.Serialize(saved));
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

    private List<ProductDraft> LastSaved() => JsonSerializer.Deserialize<List<ProductDraft>>(
        (string)JSInterop.Invocations["sessionStorage.setItem"].Last(call => (string?)call.Arguments[0] == Saved).Arguments[1]!)!;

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
        Assert.Contains("Searching shops", page.Markup);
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
        var page = Open(Draft("Processor"));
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
        Assert.Empty(JSInterop.Invocations["sessionStorage.setItem"]);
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

    private static Task<IReadOnlyList<ShopResults>?> Ask(FakeApi api) =>
        new ProductSearch(new HttpClient(api) { BaseAddress = new Uri("https://pounce.example/") }).SearchAsync("ryzen");

    private sealed class FakeApi(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => answer(request);
    }
}
