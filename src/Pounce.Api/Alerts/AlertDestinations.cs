using Microsoft.EntityFrameworkCore;
using Pounce.Core.Alerts;
using Pounce.Core.Data;
using Pounce.Core.Users;

namespace Pounce.Api.Alerts;

/// <param name="Email">Whether alerts are emailed to their sign-in address.</param>
public sealed record AlertDestinationList(bool Email, DiscordConnection Discord);

/// <param name="Available">False until the Owner has set up Discord's app.</param>
/// <param name="ConnectAddress">Where "Connect Discord" goes. The site adds its own state to it.</param>
/// <param name="Id">The connected channel, if there is one.</param>
public sealed record DiscordConnection(bool Available, string? ConnectAddress, Guid? Id);

/// <param name="Code">What Discord gave the browser after they picked a channel.</param>
public sealed record ConnectDiscordRequest(string Code);

public static class AlertDestinations
{
    public static void MapAlertDestinations(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/alert-destinations", ListAsync);
        app.MapPost("/api/alert-destinations/discord", ConnectDiscordAsync);
        app.MapDelete("/api/alert-destinations/{id:guid}", DisconnectAsync);
        app.MapPost("/api/alert-destinations/{id:guid}/undo-disconnect", UndoAsync);
    }

    private static async Task<AlertDestinationList> ListAsync(
        ICurrentUser user, IPounceDatabase databases, IServiceProvider services, CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        var mine = await Mine(database, user).Where(d => d.Enabled).Select(d => new { d.Id, d.Type }).ToListAsync(cancellationToken);
        // Someone who hasn't saved anything yet gets email as soon as they do.
        var email = mine.Any(d => d.Type == ChannelType.Email) || !await Mine(database, user).AnyAsync(d => d.Type == ChannelType.Email, cancellationToken);
        var app = services.GetService<DiscordApp>();
        return new(email, new(app is not null, app?.ConnectAddress, mine.FirstOrDefault(d => d.Type == ChannelType.Discord)?.Id));
    }

    /// <summary>Replaces any channel they connected before, which is then deleted on Discord's side.</summary>
    private static async Task<IResult> ConnectDiscordAsync(
        ConnectDiscordRequest request, ICurrentUser user, IPounceDatabase databases, IServiceProvider services, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (services.GetService<DiscordApp>() is not { } app) return Results.NotFound();
        if (string.IsNullOrWhiteSpace(request.Code)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["code"] = ["Connect Discord again"] });
        var discord = services.GetRequiredService<Discord>();
        if (await discord.ConnectAsync(app, request.Code, cancellationToken) is not { } webhook)
            return Results.Problem("Discord didn’t accept that. Try connecting again", statusCode: StatusCodes.Status400BadRequest);

        await using var database = await databases.ConnectAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var owner = await People.AddAsync(database, user.LoginId, now, cancellationToken);
        var locked = await services.GetRequiredService<ISecretBox>().LockAsync(webhook, owner, cancellationToken);
        await database.NotificationDestinations.Where(d => d.OwnerId == owner && d.Type == ChannelType.Discord && d.DisconnectedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(d => d.Enabled, false).SetProperty(d => d.DisconnectedAt, now), cancellationToken);
        var destination = new NotificationDestination
        {
            OwnerId = owner,
            Type = ChannelType.Discord,
            Name = "Discord",
            Settings = locked,
            IsDefault = true,
            CreatedAt = now,
        };
        database.NotificationDestinations.Add(destination);
        await database.SaveChangesAsync(CancellationToken.None);
        return Results.Created($"/api/alert-destinations/{destination.Id}", new { destination.Id });
    }

    /// <summary>Only Discord can be disconnected for now. Turning email off comes with the destinations page.</summary>
    private static async Task<IResult> DisconnectAsync(
        Guid id, ICurrentUser user, IPounceDatabase databases, TimeProvider clock, CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var changed = await MyDiscord(database, id, user).Where(d => d.DisconnectedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(d => d.Enabled, false).SetProperty(d => d.DisconnectedAt, now), cancellationToken);
        return changed == 1 || await MyDiscord(database, id, user).AnyAsync(cancellationToken) ? Results.NoContent() : Results.NotFound();
    }

    private static async Task<IResult> UndoAsync(
        Guid id, ICurrentUser user, IPounceDatabase databases, TimeProvider clock, CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        var earliest = clock.GetUtcNow() - DiscordCleanup.UndoTime;
        // Only one channel at a time, so it can't come back once they've connected another.
        await MyDiscord(database, id, user)
            .Where(d => d.DisconnectedAt >= earliest && d.Settings != null
                && !database.NotificationDestinations.Any(other => other.OwnerId == d.OwnerId && other.Type == ChannelType.Discord && other.DisconnectedAt == null))
            .ExecuteUpdateAsync(set => set.SetProperty(d => d.Enabled, true).SetProperty(d => d.DisconnectedAt, (DateTimeOffset?)null), cancellationToken);
        var found = await MyDiscord(database, id, user).Select(d => new { d.DisconnectedAt }).ToListAsync(cancellationToken);
        return found switch
        {
            [] => Results.NotFound(),
            [{ DisconnectedAt: null }] => Results.NoContent(),
            _ => Results.Problem("It's too late to undo this", statusCode: StatusCodes.Status409Conflict),
        };
    }

    /// <summary>Someone else's destination looks exactly like one that doesn't exist.</summary>
    private static IQueryable<NotificationDestination> Mine(PounceContext database, ICurrentUser user) =>
        database.NotificationDestinations.Where(d => database.Users.Any(u => u.Id == d.OwnerId && u.LoginId == user.LoginId));

    private static IQueryable<NotificationDestination> MyDiscord(PounceContext database, Guid id, ICurrentUser user) =>
        Mine(database, user).Where(d => d.Id == id && d.Type == ChannelType.Discord);
}
