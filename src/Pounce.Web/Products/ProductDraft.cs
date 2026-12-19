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

public static class Money
{
    public static string Show(decimal? price) =>
        price is { } known ? "£" + known.ToString("N2", CultureInfo.InvariantCulture) : "Price unknown";
}

/// <summary>Keeps unsaved products in this browser tab, so a refresh doesn't lose them. Each person has their own.</summary>
public sealed class DraftStore(IJSRuntime browser)
{
    public async Task<DraftList> LoadAsync(string person)
    {
        var saved = await browser.InvokeAsync<string?>("sessionStorage.getItem", Key(person));
        try
        {
            if (saved is not null && JsonSerializer.Deserialize<DraftList>(saved) is { Products: not null } list) return list;
        }
        catch (JsonException)
        {
            // Saved by an older version of the site.
        }
        return new DraftList(Guid.NewGuid(), []);
    }

    public ValueTask SaveAsync(string person, DraftList list) =>
        browser.InvokeVoidAsync("sessionStorage.setItem", Key(person), JsonSerializer.Serialize(list));

    private static string Key(string person) => $"pounce-products-{person}";
}
