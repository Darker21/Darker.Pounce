using System.Net;

namespace Pounce.Web.Alerts;

/// <param name="Unread">Counts every unread alert, not only the latest.</param>
public sealed record AlertList(int Unread, IReadOnlyList<AlertSummary> Latest);

/// <param name="Price">For one item.</param>
public sealed record AlertSummary(Guid Id, Guid WatchId, string Product, string Shop, decimal Price, bool IncludesDelivery, DateTimeOffset CreatedAt, bool Read);

public interface IAlertService
{
    /// <returns>Null if Pounce couldn't be reached.</returns>
    Task<AlertList?> ListAsync();

    /// <returns>False if there was no clear answer. Trying again is safe.</returns>
    Task<bool> ReadAsync(Guid id);

    /// <param name="upTo">When the newest alert on screen was made, so one that arrived since stays unread.</param>
    /// <returns>False if there was no clear answer. Trying again is safe.</returns>
    Task<bool> ReadAllAsync(DateTimeOffset upTo);
}

public sealed class AlertService(HttpClient api) : IAlertService
{
    public async Task<AlertList?> ListAsync() => (await api.TryReadAsync<AlertList>("api/alerts")).Found;

    // If it isn't there, they've since replaced the product it was about.
    public async Task<bool> ReadAsync(Guid id) =>
        await api.TrySendAsync(HttpMethod.Post, $"api/alerts/{id}/read") is HttpStatusCode.NoContent or HttpStatusCode.NotFound;

    public async Task<bool> ReadAllAsync(DateTimeOffset upTo) =>
        await api.TrySendAsync(HttpMethod.Post, "api/alerts/read-all", new { upTo }) is HttpStatusCode.NoContent;
}
