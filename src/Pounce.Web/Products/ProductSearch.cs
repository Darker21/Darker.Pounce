using System.Net.Http.Json;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;

namespace Pounce.Web.Products;

/// <param name="Problem">What to tell the person if this shop couldn't be searched.</param>
public sealed record ShopResults(Guid ShopId, string Shop, string? Problem, IReadOnlyList<Match> Matches);

/// <param name="ExternalId">The product's ID within its shop.</param>
/// <param name="Watched">This person's own watch on it, if they have one.</param>
public sealed record Match(string ExternalId, string Title, decimal? Price, Uri? Address, WatchedAs? Watched = null);

public sealed record WatchedAs(Guid Id, string Name, bool Expired = false);

public interface IProductSearch
{
    /// <returns>Each shop's matches, or null if Pounce couldn't be reached.</returns>
    Task<IReadOnlyList<ShopResults>?> SearchAsync(string query);
}

public sealed class ProductSearch(HttpClient api) : IProductSearch
{
    public async Task<IReadOnlyList<ShopResults>?> SearchAsync(string query)
    {
        try
        {
            using var response = await api.PostAsJsonAsync("api/products/search", new { query });
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<List<ShopResults>>();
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
