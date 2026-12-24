using System.Net;
using System.Text.Json.Serialization;

namespace Pounce.Web.Alerts;

/// <param name="Unread">Counts every unread alert, not only the latest.</param>
public sealed record AlertList(int Unread, IReadOnlyList<AlertSummary> Latest);

[JsonConverter(typeof(JsonStringEnumConverter<AlertType>))]
public enum AlertType { TargetPrice, ListingGone, SourceBroken, ChecksFailing, ProductFailing, BudgetNearlyUsedUp, BudgetUsedUp, RequestsNearlyUsedUp, RequestsUsedUp }

/// <summary>SourceFailing means no other check there has worked lately. NobodyToTell means they've been told or it's working again.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Forwarding>))]
public enum Forwarding { Ready, SourceFailing, NobodyToTell, Done }

/// <param name="WatchId">Null for an Owner's alert, which isn't about one product.</param>
/// <param name="Price">For one item. Only price alerts have one.</param>
/// <param name="OtherShops">For a listing that's gone: how many of the product's other shops are still checked daily.</param>
/// <param name="Forwarding">For failing checks: whether an Owner can tell the people affected, as things stand now.</param>
public sealed record AlertSummary(
    Guid Id, AlertType Type, Guid? WatchId, string? Product, string Shop, decimal? Price, bool IncludesDelivery, int OtherShops, DateTimeOffset CreatedAt, bool Read,
    Forwarding? Forwarding = null);

public interface IAlertService
{
    /// <returns>Null if Pounce couldn't be reached.</returns>
    Task<AlertList?> ListAsync();

    /// <returns>False if there was no clear answer. Trying again is safe.</returns>
    Task<bool> ReadAsync(Guid id);

    /// <param name="upTo">When the newest alert on screen was made, so one that arrived since stays unread.</param>
    /// <returns>False if there was no clear answer. Trying again is safe.</returns>
    Task<bool> ReadAllAsync(DateTimeOffset upTo);

    /// <summary>Tells the people whose products are failing. Only for Owners.</summary>
    /// <returns>False if it can't be done any more, or null if there was no clear answer. Trying again is safe.</returns>
    Task<bool?> ForwardAsync(Guid id);
}

public sealed class AlertService(HttpClient api) : IAlertService
{
    public async Task<AlertList?> ListAsync() => (await api.TryReadAsync<AlertList>("api/alerts")).Found;

    // If it isn't there, they've since replaced the product it was about.
    public async Task<bool> ReadAsync(Guid id) =>
        await api.TrySendAsync(HttpMethod.Post, $"api/alerts/{id}/read") is HttpStatusCode.NoContent or HttpStatusCode.NotFound;

    public async Task<bool> ReadAllAsync(DateTimeOffset upTo) =>
        await api.TrySendAsync(HttpMethod.Post, "api/alerts/read-all", new { upTo }) is HttpStatusCode.NoContent;

    public async Task<bool?> ForwardAsync(Guid id) => await api.TrySendAsync(HttpMethod.Post, $"api/alerts/{id}/forward") switch
    {
        HttpStatusCode.NoContent => true,
        HttpStatusCode.Conflict or HttpStatusCode.NotFound => false,
        _ => null,
    };
}
