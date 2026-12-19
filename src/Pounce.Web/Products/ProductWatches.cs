using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;

namespace Pounce.Web.Products;

public interface IProductWatches
{
    /// <summary>Saves every product or none. Sending the same <paramref name="requestId"/> again never adds them twice.</summary>
    /// <returns>
    /// What to fix, by the product's client ID, or under another name if it isn't about one product. It's empty if they
    /// were saved, and null if there was no clear answer.
    /// </returns>
    Task<IReadOnlyDictionary<string, string[]>?> AddAsync(Guid requestId, IReadOnlyList<ProductDraft> products);
}

public sealed class ProductWatches(HttpClient api) : IProductWatches
{
    private sealed record Refusal(Dictionary<string, string[]>? Errors);

    public async Task<IReadOnlyDictionary<string, string[]>?> AddAsync(Guid requestId, IReadOnlyList<ProductDraft> products)
    {
        try
        {
            using var response = await api.PostAsJsonAsync("api/product-watches", new
            {
                requestId,
                products = products.Select(product => new
                {
                    product.ClientId,
                    product.Name,
                    product.TargetPrice,
                    listings = product.Matches.Select(match => new { match.ShopId, match.Match.ExternalId }),
                }),
            });
            if (response.StatusCode == HttpStatusCode.BadRequest)
                return (await response.Content.ReadFromJsonAsync<Refusal>())?.Errors is { Count: > 0 } errors ? errors : null;
            response.EnsureSuccessStatusCode();
            return new Dictionary<string, string[]>();
        }
        catch (AccessTokenNotAvailableException expired)
        {
            // Their login ran out and couldn't be renewed, so they need to sign in again.
            expired.Redirect();
            return null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }
}
