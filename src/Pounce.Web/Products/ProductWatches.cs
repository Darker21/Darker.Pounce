using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;

namespace Pounce.Web.Products;

/// <param name="Shop">Where the best price is, or every shop being watched if there's no price yet.</param>
/// <param name="Change">How the best price differs from the check before. Null if it isn't known.</param>
public sealed record WatchSummary(Guid Id, string Name, string Shop, decimal TargetPrice, BestPrice? BestPrice, decimal? Change, WatchStatus Status);

/// <param name="Amount">For one item.</param>
public sealed record BestPrice(decimal Amount, bool IncludesDelivery);

/// <param name="History">The best price on each day there was one, oldest first.</param>
public sealed record WatchDetails(WatchSummary Summary, IReadOnlyList<DayPrice> History, IReadOnlyList<ShopPrice> Shops, DateTimeOffset ExpiresAt);

public sealed record DayPrice(DateOnly Day, decimal Amount, bool IncludesDelivery);

/// <param name="Reference">The product's ID at that shop, because a shop can be there twice.</param>
/// <param name="Price">The newest one, however old.</param>
public sealed record ShopPrice(string Shop, string Reference, BestPrice? Price, DateTimeOffset? CheckedAt, bool NoLongerFound, Uri? Address = null);

[JsonConverter(typeof(JsonStringEnumConverter<WatchStatus>))]
public enum WatchStatus { Waiting, BelowTarget, ChecksDelayed, NoLongerFound, Expired }

public interface IProductWatches
{
    /// <returns>Everything this person watches, or null if Pounce couldn't be reached.</returns>
    Task<IReadOnlyList<WatchSummary>?> ListAsync();

    /// <returns>The product, if they're watching it, and whether there was a clear answer.</returns>
    Task<(WatchDetails? Watch, bool Answered)> ShowAsync(Guid id);

    /// <summary>Saves every product or none. Sending the same <paramref name="requestId"/> again never adds them twice.</summary>
    /// <returns>
    /// What to fix, by the product's client ID, or under another name if it isn't about one product. It's empty if they
    /// were saved, and null if there was no clear answer.
    /// </returns>
    Task<IReadOnlyDictionary<string, string[]>?> AddAsync(Guid requestId, IReadOnlyList<ProductDraft> products);

    /// <returns>False if there was no clear answer. Trying again is safe.</returns>
    Task<bool> StopAsync(Guid id);

    /// <returns>False if it's too late, or they've added the product again since. Null if there was no clear answer.</returns>
    Task<bool?> UndoStopAsync(Guid id);

    /// <summary>Watches it for the full length again, starting now.</summary>
    /// <returns>False if they've stopped watching it. Null if there was no clear answer. Trying again is safe.</returns>
    Task<bool?> RenewAsync(Guid id);
}

public sealed class ProductWatches(HttpClient api) : IProductWatches
{
    private sealed record Refusal(Dictionary<string, string[]>? Errors);

    public async Task<IReadOnlyList<WatchSummary>?> ListAsync() => (await ReadAsync<List<WatchSummary>>("api/product-watches")).Found;

    public Task<(WatchDetails? Watch, bool Answered)> ShowAsync(Guid id) => ReadAsync<WatchDetails>($"api/product-watches/{id}");

    private async Task<(T? Found, bool Answered)> ReadAsync<T>(string address) where T : class
    {
        try
        {
            return (await api.GetFromJsonAsync<T>(address), true);
        }
        catch (HttpRequestException missing) when (missing.StatusCode == HttpStatusCode.NotFound)
        {
            return (null, true);
        }
        catch (AccessTokenNotAvailableException expired)
        {
            // Their login ran out and couldn't be renewed, so they need to sign in again.
            expired.Redirect();
            return (null, false);
        }
        catch (Exception problem) when (problem is HttpRequestException or JsonException)
        {
            return (null, false);
        }
    }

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

    // If it isn't there, they've already stopped it somewhere else.
    public async Task<bool> StopAsync(Guid id) =>
        await SendAsync(HttpMethod.Delete, $"api/product-watches/{id}") is HttpStatusCode.NoContent or HttpStatusCode.NotFound;

    public async Task<bool?> UndoStopAsync(Guid id) => await SendAsync(HttpMethod.Post, $"api/product-watches/{id}/undo-stop") switch
    {
        HttpStatusCode.NoContent => true,
        HttpStatusCode.NotFound or HttpStatusCode.Conflict => false,
        _ => null,
    };

    public async Task<bool?> RenewAsync(Guid id) => await SendAsync(HttpMethod.Post, $"api/product-watches/{id}/renew") switch
    {
        HttpStatusCode.NoContent => true,
        HttpStatusCode.NotFound => false,
        _ => null,
    };

    private async Task<HttpStatusCode?> SendAsync(HttpMethod method, string address)
    {
        try
        {
            using var request = new HttpRequestMessage(method, address);
            using var response = await api.SendAsync(request);
            return response.StatusCode;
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
