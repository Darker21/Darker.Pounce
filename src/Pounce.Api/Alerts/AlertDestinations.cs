using Microsoft.EntityFrameworkCore;
using Pounce.Core.Alerts;
using Pounce.Core.Data;
using Pounce.Core.Users;

namespace Pounce.Api.Alerts;

/// <param name="Destinations">Email first, then each Discord channel, oldest first.</param>
public sealed record AlertDestinationList(IReadOnlyList<AlertDestination> Destinations, DiscordConnection Discord);

/// <param name="Id">Null for email until they've saved something, when it's added for them.</param>
/// <param name="Type">"Email" or "Discord".</param>
/// <param name="IsDefault">Whether it's used for every product that hasn't chosen its own.</param>
public sealed record AlertDestination(Guid? Id, string Type, string Name, bool IsDefault);

/// <summary>Anything null stays as it is.</summary>
public sealed record ChangeDestinationRequest(string? Name, bool? IsDefault);

/// <param name="Available">False until the Owner has set up Discord's app.</param>
/// <param name="ConnectAddress">Where "Connect Discord" goes. The site adds its own state to it.</param>
/// <param name="CanPaste">Whether webhook addresses can be saved. That doesn't need Discord's app.</param>
public sealed record DiscordConnection(bool Available, string? ConnectAddress, bool CanPaste);

/// <param name="Code">What Discord gave the browser after they picked a channel.</param>
public sealed record ConnectDiscordRequest(string Code);

/// <param name="Address">A webhook they made in Discord. It works like a password, so never log or return it.</param>
public sealed record PasteWebhookRequest(string? Address);

public static class AlertDestinations
{
    public static void MapAlertDestinations(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/alert-destinations", ListAsync);
        app.MapPost("/api/alert-destinations/discord", ConnectDiscordAsync);
        app.MapPost("/api/alert-destinations/discord/webhook", PasteWebhookAsync);
        app.MapPut("/api/alert-destinations/{id:guid}", ChangeAsync);
        app.MapDelete("/api/alert-destinations/{id:guid}", DisconnectAsync);
        app.MapPost("/api/alert-destinations/{id:guid}/undo-disconnect", UndoAsync);
        app.MapPost("/api/alert-destinations/{id:guid}/test", TestAsync);
    }

    private static readonly TimeSpan TestsEvery = TimeSpan.FromMinutes(1);

    private const int LongestName = 50;

    private static async Task<AlertDestinationList> ListAsync(
        ICurrentUser user, IPounceDatabase databases, IServiceProvider services, CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        var mine = await Mine(database, user).Where(d => d.Enabled).OrderBy(d => d.CreatedAt).ThenBy(d => d.Id)
            .Select(d => new { d.Id, d.Type, d.Name, d.IsDefault }).ToListAsync(cancellationToken);
        var list = mine.OrderBy(d => d.Type).Select(d => new AlertDestination(d.Id, d.Type.ToString(), d.Name, d.IsDefault)).ToList();
        // Someone who hasn't saved anything yet gets email as soon as they do.
        if (!mine.Any(d => d.Type == ChannelType.Email)) list.Insert(0, new(null, nameof(ChannelType.Email), "Email", true));
        var app = services.GetService<DiscordApp>();
        return new(list, new(app is not null, app?.ConnectAddress, services.GetService<Discord>() is not null));
    }

    private static async Task<IResult> ConnectDiscordAsync(
        ConnectDiscordRequest request, ICurrentUser user, IPounceDatabase databases, IServiceProvider services, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (services.GetService<DiscordApp>() is not { } app) return Results.NotFound();
        if (string.IsNullOrWhiteSpace(request.Code)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["code"] = ["Connect Discord again"] });
        var discord = services.GetRequiredService<Discord>();
        if (await discord.ConnectAsync(app, request.Code, cancellationToken) is not { } webhook)
            return Results.Problem("Discord didn’t accept that. Try connecting again", statusCode: StatusCodes.Status400BadRequest);
        return await AddChannelAsync(webhook, pasted: false, user, databases, services, clock, cancellationToken);
    }

    /// <summary>Posts to the channel before saving it, so a mistyped or deleted webhook is caught straight away.</summary>
    private static async Task<IResult> PasteWebhookAsync(
        PasteWebhookRequest request, ICurrentUser user, IPounceDatabase databases, IServiceProvider services, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (services.GetService<Discord>() is not { } discord) return Results.NotFound();
        if (Discord.ReadPasted(request.Address) is not { } webhook
            || !await discord.PostAsync(webhook, "This channel is now connected to Pounce. Price alerts can be posted here.", cancellationToken))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["address"] = ["Discord doesn’t recognise that address. Copy it again"] });
        return await AddChannelAsync(webhook, pasted: true, user, databases, services, clock, cancellationToken);
    }

    /// <summary>
    /// Adds a channel beside any they already have. Only their first is a default, because another is probably for certain
    /// products, and would otherwise get every alert.
    /// </summary>
    private static async Task<IResult> AddChannelAsync(
        string webhook, bool pasted, ICurrentUser user, IPounceDatabase databases, IServiceProvider services, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var owner = await People.AddAsync(database, user.LoginId, now, cancellationToken);
        var locked = await services.GetRequiredService<ISecretBox>().LockAsync(webhook, owner, cancellationToken);
        var names = await database.NotificationDestinations.Where(d => d.OwnerId == owner && d.Type == ChannelType.Discord && d.Enabled)
            .Select(d => d.Name).ToListAsync(cancellationToken);
        var name = Enumerable.Range(1, names.Count + 1).Select(n => n == 1 ? "Discord" : $"Discord {n}")
            .First(n => !names.Contains(n, StringComparer.OrdinalIgnoreCase));
        var destination = new NotificationDestination
        {
            OwnerId = owner,
            Type = ChannelType.Discord,
            Name = name,
            Settings = locked,
            Pasted = pasted,
            IsDefault = names.Count == 0,
            CreatedAt = now,
        };
        database.NotificationDestinations.Add(destination);
        await database.SaveChangesAsync(CancellationToken.None);
        return Results.Created($"/api/alert-destinations/{destination.Id}", new { destination.Id });
    }

    private static async Task<IResult> ChangeAsync(
        Guid id, ChangeDestinationRequest request, ICurrentUser user, IPounceDatabase databases, CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        var mine = Mine(database, user).Where(d => d.Id == id && d.Enabled);
        if (await mine.Select(d => (ChannelType?)d.Type).SingleOrDefaultAsync(cancellationToken) is not { } type) return Results.NotFound();

        var name = request.Name?.Trim();
        if (name is not null)
        {
            var problem = type != ChannelType.Discord ? "Only Discord channels can be renamed"
                : name.Length is 0 or > LongestName ? $"Enter a name of up to {LongestName} characters"
                : (await Mine(database, user).Where(d => d.Id != id && d.Enabled).Select(d => d.Name).ToListAsync(cancellationToken))
                    .Contains(name, StringComparer.OrdinalIgnoreCase) ? "You already use that name. Enter a different one"
                : null;
            if (problem is not null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = [problem] });
        }
        await mine.ExecuteUpdateAsync(
            set => set.SetProperty(d => d.Name, d => name ?? d.Name).SetProperty(d => d.IsDefault, d => request.IsDefault ?? d.IsDefault), cancellationToken);
        return Results.NoContent();
    }

    /// <summary>Only for Discord. Email is turned off by not being a default.</summary>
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
        await MyDiscord(database, id, user)
            .Where(d => d.DisconnectedAt >= earliest && d.Settings != null)
            .ExecuteUpdateAsync(set => set.SetProperty(d => d.Enabled, true).SetProperty(d => d.DisconnectedAt, (DateTimeOffset?)null), cancellationToken);
        var found = await MyDiscord(database, id, user).Select(d => new { d.DisconnectedAt }).ToListAsync(cancellationToken);
        return found switch
        {
            [] => Results.NotFound(),
            [{ DisconnectedAt: null }] => Results.NoContent(),
            _ => Results.Problem("It's too late to undo this", statusCode: StatusCodes.Status409Conflict),
        };
    }

    /// <summary>
    /// The channel's own Lambda sends it, the same way as a real alert, so a test that arrives shows alerts will too. At
    /// most one a minute for each destination, so it can't be used to flood an inbox or channel.
    /// </summary>
    private static async Task<IResult> TestAsync(
        Guid id, ICurrentUser user, IPounceDatabase databases, IServiceProvider services, TimeProvider clock, CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        var mine = Mine(database, user).Where(d => d.Id == id && d.Enabled);
        if (await mine.Select(d => (ChannelType?)d.Type).SingleOrDefaultAsync(cancellationToken) is not { } type) return Results.NotFound();
        if (services.GetService<IAlertPublisher>() is not { } publisher)
            return Results.Problem("Tests can only be sent from the live site", statusCode: StatusCodes.Status503ServiceUnavailable);

        var now = clock.GetUtcNow();
        var lastAllowed = now - TestsEvery;
        if (await mine.Where(d => d.TestedAt == null || d.TestedAt <= lastAllowed)
                .ExecuteUpdateAsync(set => set.SetProperty(d => d.TestedAt, now), cancellationToken) == 0)
            return Results.Problem("You can send another test a minute after the last one", statusCode: StatusCodes.Status429TooManyRequests);
        try
        {
            await publisher.PublishTestAsync(id, type, cancellationToken);
        }
        catch (Exception problem) when (problem is not OperationCanceledException)
        {
            services.GetRequiredService<ILogger<AlertDestinationList>>().LogWarning("Test for {Destination} wasn't published: {Problem}", id, problem.GetType().Name);
            return Results.Problem("Pounce couldn’t send the test. Try again in a minute", statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        return Results.Accepted();
    }

    /// <summary>Someone else's destination looks exactly like one that doesn't exist.</summary>
    private static IQueryable<NotificationDestination> Mine(PounceContext database, ICurrentUser user) =>
        database.NotificationDestinations.Where(d => database.Users.Any(u => u.Id == d.OwnerId && u.LoginId == user.LoginId));

    private static IQueryable<NotificationDestination> MyDiscord(PounceContext database, Guid id, ICurrentUser user) =>
        Mine(database, user).Where(d => d.Id == id && d.Type == ChannelType.Discord);
}
