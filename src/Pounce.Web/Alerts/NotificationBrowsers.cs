using System.Net;
using Microsoft.JSInterop;

namespace Pounce.Web.Alerts;

/// <param name="PublicKey">Null until the Owner has set up signing, so no browser can be added yet.</param>
public sealed record BrowserList(string? PublicKey, IReadOnlyList<AddedBrowser> Browsers);

public sealed record AddedBrowser(Guid Id, string Name);

public interface INotificationBrowsers
{
    /// <returns>Null if Pounce couldn't be reached.</returns>
    Task<BrowserList?> ListAsync();

    /// <returns>Null if it wasn't added.</returns>
    Task<AddedBrowser?> AddAsync(string name, PushSubscription subscription);

    Task<bool> RemoveAsync(Guid id);

    Task<bool> UndoRemoveAsync(Guid id);
}

public sealed class NotificationBrowsers(HttpClient api) : INotificationBrowsers
{
    public async Task<BrowserList?> ListAsync() => (await api.TryReadAsync<BrowserList>("api/browsers")).Found;

    public async Task<AddedBrowser?> AddAsync(string name, PushSubscription subscription) => (await api.TryAskAsync<AddedBrowser>(
        HttpMethod.Post, "api/browsers", new { name, subscription.Endpoint, subscription.P256dh, subscription.Auth })).Found;

    public async Task<bool> RemoveAsync(Guid id) =>
        await api.TrySendAsync(HttpMethod.Delete, $"api/browsers/{id}") is HttpStatusCode.NoContent or HttpStatusCode.NotFound;

    public async Task<bool> UndoRemoveAsync(Guid id) => await api.TrySendAsync(HttpMethod.Post, $"api/browsers/{id}/undo-remove") is HttpStatusCode.NoContent;
}

/// <param name="Support">"ready", "blocked" by the person, "home-screen" if Pounce must be added there first, or "none".</param>
/// <param name="Name">Such as "Chrome on Windows".</param>
/// <param name="AddedId">Which of the person's browsers this is, if it's been added here before.</param>
public sealed record BrowserState(string Support, string Name, Guid? AddedId);

/// <param name="Endpoint">Works like a password, so never log or keep it.</param>
public sealed record PushSubscription(string Endpoint, string P256dh, string Auth);

/// <summary>The browser Pounce is open in now.</summary>
public interface IThisBrowser
{
    Task<BrowserState> StateAsync();

    /// <summary>Asks for permission, so only call it when someone presses a button.</summary>
    /// <returns>Null if they refused or the browser couldn't.</returns>
    Task<PushSubscription?> SubscribeAsync(string publicKey);

    Task RememberAsync(Guid id);
}

public sealed class ThisBrowser(IJSRuntime browser) : IThisBrowser
{
    private IJSObjectReference? _script;

    public async Task<BrowserState> StateAsync() => await (await ScriptAsync()).InvokeAsync<BrowserState>("state");

    public async Task<PushSubscription?> SubscribeAsync(string publicKey) => await (await ScriptAsync()).InvokeAsync<PushSubscription?>("subscribe", publicKey);

    public async Task RememberAsync(Guid id) => await (await ScriptAsync()).InvokeVoidAsync("remember", id);

    private async Task<IJSObjectReference> ScriptAsync() => _script ??= await browser.InvokeAsync<IJSObjectReference>("import", "./js/this-browser.js");
}
