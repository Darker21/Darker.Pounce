using System.Globalization;
using System.Text.Json;
using Microsoft.JSInterop;

namespace Pounce.Web.Products;

/// <summary>A product that's ready to watch but not saved yet.</summary>
/// <param name="ClientId">Links a problem with the request back to its row.</param>
public sealed record ProductDraft(Guid ClientId, string Name, decimal TargetPrice, IReadOnlyList<ChosenMatch> Matches);

public sealed record ChosenMatch(Guid ShopId, string Shop, Match Match)
{
    public bool IsSameListing(ChosenMatch other) => ShopId == other.ShopId && Match.ExternalId == other.Match.ExternalId;
}

/// <param name="RequestId">
/// Changes whenever the products do. If an answer is lost, sending the same list again is safe, and a changed list is never
/// mistaken for the one already saved.
/// </param>
public sealed record DraftList(Guid RequestId, List<ProductDraft> Products);

/// <summary>What was in the product dialog when the page went away, so coming back doesn't cost another search.</summary>
/// <param name="Editing">The product being edited, or null if it's a new one.</param>
public sealed record UnfinishedProduct(
    Guid? Editing, string Query, string Name, decimal? TargetPrice, IReadOnlyList<ChosenMatch> Chosen, IReadOnlyList<ShopResults>? Results);

public static class Money
{
    public static string Show(decimal? price) =>
        price is { } known ? "£" + known.ToString("N2", CultureInfo.InvariantCulture) : "Price unknown";
}

/// <summary>Keeps unsaved products in this browser tab, so a refresh doesn't lose them. Each person has their own.</summary>
public sealed class DraftStore(IJSRuntime browser)
{
    public async Task<DraftList> LoadAsync(string person) =>
        await ReadAsync<DraftList>(Key(person)) is { Products: not null } list ? list : new DraftList(Guid.NewGuid(), []);

    public ValueTask SaveAsync(string person, DraftList list) =>
        browser.InvokeVoidAsync("sessionStorage.setItem", Key(person), JsonSerializer.Serialize(list));

    public async Task<UnfinishedProduct?> LoadUnfinishedAsync(string person) =>
        await ReadAsync<UnfinishedProduct>(UnfinishedKey(person)) is { Query: not null, Name: not null, Chosen: not null } product ? product : null;

    public ValueTask SaveUnfinishedAsync(string person, UnfinishedProduct product) =>
        browser.InvokeVoidAsync("sessionStorage.setItem", UnfinishedKey(person), JsonSerializer.Serialize(product));

    public ValueTask ForgetUnfinishedAsync(string person) => browser.InvokeVoidAsync("sessionStorage.removeItem", UnfinishedKey(person));

    private async Task<T?> ReadAsync<T>(string key) where T : class
    {
        var saved = await browser.InvokeAsync<string?>("sessionStorage.getItem", key);
        try
        {
            return saved is null ? null : JsonSerializer.Deserialize<T>(saved);
        }
        catch (JsonException)
        {
            // Saved by an older version of the site.
            return null;
        }
    }

    private static string Key(string person) => $"pounce-products-{person}";

    private static string UnfinishedKey(string person) => $"pounce-unfinished-{person}";
}
