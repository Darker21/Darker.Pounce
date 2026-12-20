using System.Net;

namespace Pounce.Web.Alerts;

/// <param name="Email">Whether alerts are emailed to their sign-in address.</param>
/// <param name="EmailId">Null until they've saved something, when email is added for them.</param>
public sealed record AlertDestinationList(bool Email, Guid? EmailId, DiscordConnection Discord);

/// <param name="Available">False until the Owner has set up Discord's app.</param>
/// <param name="ConnectAddress">Where "Connect Discord" goes, before the site adds its state.</param>
/// <param name="Id">The connected channel, if there is one.</param>
public sealed record DiscordConnection(bool Available, string? ConnectAddress, Guid? Id);

public enum ConnectResult { Connected, Refused, NoAnswer }

public enum TestOutcome { Sent, TooSoon, Failed, NoAnswer }

public interface IAlertDestinations
{
    /// <returns>Null if Pounce couldn't be reached.</returns>
    Task<AlertDestinationList?> ListAsync();

    Task<ConnectResult> ConnectDiscordAsync(string code);

    /// <returns>Null if there was no clear answer. Trying again is safe.</returns>
    Task<bool?> DisconnectAsync(Guid id);

    /// <returns>False if it's too late. Null if there was no clear answer.</returns>
    Task<bool?> UndoDisconnectAsync(Guid id);

    Task<TestOutcome> TestAsync(Guid id);
}

public sealed class AlertDestinations(HttpClient api) : IAlertDestinations
{
    public async Task<AlertDestinationList?> ListAsync() => (await api.TryReadAsync<AlertDestinationList>("api/alert-destinations")).Found;

    public async Task<ConnectResult> ConnectDiscordAsync(string code) => await api.TrySendAsync(HttpMethod.Post, "api/alert-destinations/discord", new { code }) switch
    {
        HttpStatusCode.Created => ConnectResult.Connected,
        HttpStatusCode.BadRequest or HttpStatusCode.NotFound => ConnectResult.Refused,
        _ => ConnectResult.NoAnswer,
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
