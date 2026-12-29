using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pounce.Core.Alerts;
using Pounce.Core.Data;
using Pounce.Core.Users;

namespace Pounce.Api.Alerts;

/// <param name="PublicKey">What a browser needs before it can be added. Null until the Owner has set up signing.</param>
public sealed record BrowserList(string? PublicKey, IReadOnlyList<AddedBrowser> Browsers);

public sealed record AddedBrowser(Guid Id, string Name);

/// <param name="Name">Such as "Chrome on Windows".</param>
public sealed record AddBrowserRequest(string? Name, string? Endpoint, string? P256dh, string? Auth);

/// <summary>The browsers a person can get notifications in.</summary>
public static class NotificationBrowsers
{
    private const int LongestName = 50;

    public static void MapNotificationBrowsers(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/browsers", ListAsync);
        app.MapPost("/api/browsers", AddAsync);
        app.MapDelete("/api/browsers/{id:guid}", RemoveAsync);
        app.MapPost("/api/browsers/{id:guid}/undo-remove", UndoAsync);
    }

    private static async Task<BrowserList> ListAsync(
        ICurrentUser user, IPounceDatabase databases, IConfiguration configuration, IServiceProvider services, CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        var mine = await Mine(database, user).Where(b => b.RemovedAt == null).OrderBy(b => b.CreatedAt).ThenBy(b => b.Id)
            .Select(b => new AddedBrowser(b.Id, b.Name)).ToListAsync(cancellationToken);
        return new(PublicKey(configuration, services), mine);
    }

    private static async Task<IResult> AddAsync(
        AddBrowserRequest request, ICurrentUser user, IPounceDatabase databases, IConfiguration configuration, IServiceProvider services,
        TimeProvider clock, CancellationToken cancellationToken)
    {
        if (PublicKey(configuration, services) is null) return Results.NotFound();
        var address = new PushAddress(request.Endpoint ?? "", request.P256dh ?? "", request.Auth ?? "");
        var wanted = request.Name?.Trim();
        if (!address.IsValid || wanted is null or { Length: 0 or > LongestName })
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["browser"] = ["Pounce can’t send notifications to this browser"] });

        await using var database = await databases.ConnectAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var owner = await People.AddAsync(database, user.LoginId, now, cancellationToken);
        var locked = await services.GetRequiredService<ISecretBox>().LockAsync(JsonSerializer.Serialize(address), owner, cancellationToken);
        var names = await database.NotificationBrowsers.Where(b => b.OwnerId == owner && b.RemovedAt == null).Select(b => b.Name).ToListAsync(cancellationToken);
        var browser = new NotificationBrowser
        {
            OwnerId = owner,
            Name = Enumerable.Range(1, names.Count + 1).Select(n => n == 1 ? wanted : $"{wanted} {n}").First(n => !names.Contains(n, StringComparer.OrdinalIgnoreCase)),
            Settings = locked,
            CreatedAt = now,
        };
        database.NotificationBrowsers.Add(browser);
        await database.SaveChangesAsync(CancellationToken.None);
        return Results.Created($"/api/browsers/{browser.Id}", new AddedBrowser(browser.Id, browser.Name));
    }

    private static async Task<IResult> RemoveAsync(
        Guid id, ICurrentUser user, IPounceDatabase databases, TimeProvider clock, CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        var (mine, now) = (Mine(database, user).Where(b => b.Id == id), clock.GetUtcNow());
        var changed = await mine.Where(b => b.RemovedAt == null).ExecuteUpdateAsync(set => set.SetProperty(b => b.RemovedAt, now), cancellationToken);
        return changed == 1 || await mine.AnyAsync(cancellationToken) ? Results.NoContent() : Results.NotFound();
    }

    private static async Task<IResult> UndoAsync(
        Guid id, ICurrentUser user, IPounceDatabase databases, TimeProvider clock, CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        var (mine, earliest) = (Mine(database, user).Where(b => b.Id == id), clock.GetUtcNow() - DiscordCleanup.UndoTime);
        await mine.Where(b => b.RemovedAt >= earliest).ExecuteUpdateAsync(set => set.SetProperty(b => b.RemovedAt, (DateTimeOffset?)null), cancellationToken);
        return await mine.Select(b => new { b.RemovedAt }).ToListAsync(cancellationToken) switch
        {
            [] => Results.NotFound(),
            [{ RemovedAt: null }] => Results.NoContent(),
            _ => Results.Problem("It's too late to undo this", statusCode: StatusCodes.Status409Conflict),
        };
    }

    /// <summary>Browsers' addresses are encrypted with the same key as webhooks, so both must be set. Only looks, because making one connects to AWS.</summary>
    private static string? PublicKey(IConfiguration configuration, IServiceProvider services) =>
        configuration["Browser:PublicKey"] is { Length: > 0 } key && services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(ISecretBox)) ? key : null;

    /// <summary>Someone else's browser looks exactly like one that doesn't exist.</summary>
    private static IQueryable<NotificationBrowser> Mine(PounceContext database, ICurrentUser user) =>
        database.NotificationBrowsers.Where(b => database.Users.Any(u => u.Id == b.OwnerId && u.LoginId == user.LoginId));
}
