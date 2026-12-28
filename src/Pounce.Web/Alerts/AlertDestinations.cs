using System.Net;

namespace Pounce.Web.Alerts;

/// <param name="Destinations">Email first, then each Discord channel, oldest first.</param>
public sealed record AlertDestinationList(IReadOnlyList<AlertDestination> Destinations, DiscordConnection Discord);

/// <param name="Id">Null for email until they've saved something, when it's added for them.</param>
/// <param name="Type">"Email" or "Discord".</param>
/// <param name="IsDefault">Whether it's used for every product that hasn't chosen its own.</param>
public sealed record AlertDestination(Guid? Id, string Type, string Name, bool IsDefault);

/// <param name="DestinationIds">Null means the person's defaults. Empty means only the bell.</param>
public sealed record WatchDestinationChoice(IReadOnlyList<Guid>? DestinationIds);

/// <param name="Available">False until the Owner has set up Discord's app.</param>
/// <param name="ConnectAddress">Where "Connect Discord" goes, before the site adds its state.</param>
/// <param name="CanPaste">Whether webhook addresses can be saved. That doesn't need Discord's app.</param>
public sealed record DiscordConnection(bool Available, string? ConnectAddress, bool CanPaste);

public enum ConnectResult { Connected, Refused, NoAnswer }

public enum ChangeResult { Saved, Refused, NoAnswer }

public enum TestOutcome { Sent, TooSoon, Failed, NoAnswer }

public interface IAlertDestinations
{
    /// <returns>Null if Pounce couldn't be reached.</returns>
    Task<AlertDestinationList?> ListAsync();

    Task<ConnectResult> ConnectDiscordAsync(string code);

    /// <param name="address">Works like a password, so never log or keep it.</param>
    Task<ConnectResult> PasteWebhookAsync(string address);

    /// <summary>Anything null stays as it is.</summary>
    Task<ChangeResult> ChangeAsync(Guid id, string? name = null, bool? isDefault = null);

    /// <returns>Where one product's alerts go, or null if Pounce couldn't be reached.</returns>
    Task<WatchDestinationChoice?> ChoiceAsync(Guid watchId);

    /// <param name="destinationIds">Null for the person's defaults. Empty for only the bell.</param>
    Task<ChangeResult> ChooseAsync(Guid watchId, IReadOnlyList<Guid>? destinationIds);

    /// <returns>Null if there was no clear answer. Trying again is safe.</returns>
    Task<bool?> DisconnectAsync(Guid id);

    /// <returns>False if it's too late. Null if there was no clear answer.</returns>
    Task<bool?> UndoDisconnectAsync(Guid id);

    Task<TestOutcome> TestAsync(Guid id);
}

public sealed class AlertDestinations(HttpClient api) : IAlertDestinations
{
    public async Task<AlertDestinationList?> ListAsync() => (await api.TryReadAsync<AlertDestinationList>("api/alert-destinations")).Found;

    public async Task<ConnectResult> ConnectDiscordAsync(string code) =>
        Connected(await api.TrySendAsync(HttpMethod.Post, "api/alert-destinations/discord", new { code }));

    public async Task<ConnectResult> PasteWebhookAsync(string address) =>
        Connected(await api.TrySendAsync(HttpMethod.Post, "api/alert-destinations/discord/webhook", new { address }));

    private static ConnectResult Connected(HttpStatusCode? answer) => answer switch
    {
        HttpStatusCode.Created => ConnectResult.Connected,
        HttpStatusCode.BadRequest or HttpStatusCode.NotFound => ConnectResult.Refused,
        _ => ConnectResult.NoAnswer,
    };

    public async Task<ChangeResult> ChangeAsync(Guid id, string? name = null, bool? isDefault = null) =>
        Changed(await api.TrySendAsync(HttpMethod.Put, $"api/alert-destinations/{id}", new { name, isDefault }));

    public async Task<WatchDestinationChoice?> ChoiceAsync(Guid watchId) =>
        (await api.TryReadAsync<WatchDestinationChoice>($"api/product-watches/{watchId}/alert-destinations")).Found;

    public async Task<ChangeResult> ChooseAsync(Guid watchId, IReadOnlyList<Guid>? destinationIds) =>
        Changed(await api.TrySendAsync(HttpMethod.Put, $"api/product-watches/{watchId}/alert-destinations", new { destinationIds }));

    private static ChangeResult Changed(HttpStatusCode? answer) => answer switch
    {
        HttpStatusCode.NoContent => ChangeResult.Saved,
        HttpStatusCode.BadRequest or HttpStatusCode.NotFound => ChangeResult.Refused,
        _ => ChangeResult.NoAnswer,
    };

    public async Task<bool?> DisconnectAsync(Guid id) => await api.TrySendAsync(HttpMethod.Delete, $"api/alert-destinations/{id}") switch
    {
        HttpStatusCode.NoContent or HttpStatusCode.NotFound => true,
        _ => null,
    };

    public async Task<TestOutcome> TestAsync(Guid id) => await api.TrySendAsync(HttpMethod.Post, $"api/alert-destinations/{id}/test") switch
    {
        HttpStatusCode.Accepted => TestOutcome.Sent,
        HttpStatusCode.TooManyRequests => TestOutcome.TooSoon,
        HttpStatusCode.ServiceUnavailable or HttpStatusCode.NotFound => TestOutcome.Failed,
        _ => TestOutcome.NoAnswer,
    };

    public async Task<bool?> UndoDisconnectAsync(Guid id) => await api.TrySendAsync(HttpMethod.Post, $"api/alert-destinations/{id}/undo-disconnect") switch
    {
        HttpStatusCode.NoContent => true,
        HttpStatusCode.NotFound or HttpStatusCode.Conflict => false,
        _ => null,
    };
}
