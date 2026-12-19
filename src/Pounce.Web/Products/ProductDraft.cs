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

public static class Money
{
    public static string Show(decimal? price) =>
        price is { } known ? "£" + known.ToString("N2", CultureInfo.InvariantCulture) : "Price unknown";
}

/// <summary>Keeps unsaved products in this browser tab, so a refresh doesn't lose them. Each person has their own.</summary>
public sealed class DraftStore(IJSRuntime browser)
{
    public async Task<List<ProductDraft>> LoadAsync(string person)
    {
        var saved = await browser.InvokeAsync<string?>("sessionStorage.getItem", Key(person));
        try
        {
            return saved is null ? [] : JsonSerializer.Deserialize<List<ProductDraft>>(saved) ?? [];
        }
        catch (JsonException)
        {
            // Saved by an older version of the site.
            return [];
        }
    }

    public ValueTask SaveAsync(string person, List<ProductDraft> products) =>
        browser.InvokeVoidAsync("sessionStorage.setItem", Key(person), JsonSerializer.Serialize(products));

    private static string Key(string person) => $"pounce-products-{person}";
}
