using Microsoft.EntityFrameworkCore;
using Pounce.Core.Data;
using Pounce.Core.Sources;
using Pounce.Core.Users;

namespace Pounce.Api.Budgets;

/// <param name="Limit">What applies now.</param>
/// <param name="NextLimit">A higher limit that hasn't started yet. Null if there isn't one.</param>
/// <param name="ResetsOn">The first day of next month, in UTC.</param>
/// <param name="History">The latest changes, newest first.</param>
public sealed record BudgetDetails(
    decimal Limit, decimal? NextLimit, DateTimeOffset? NextLimitStartsAt, decimal Spent, DateOnly ResetsOn, bool Paused,
    IReadOnlyList<SourceRequests> Sources, IReadOnlyList<BudgetChangeSummary> History);

/// <param name="Most">The most requests in a billing period. Null means there's no limit.</param>
public sealed record SourceRequests(string Name, int Used, int? Most, int Free, DateOnly ResetsOn);

public sealed record BudgetChangeSummary(
    Guid Id, DateTimeOffset ChangedAt, bool ByYou, decimal OldLimit, decimal NewLimit, bool WasPaused, bool IsPaused, bool IsUndo);

public sealed record SetBudgetRequest(decimal Limit);

public sealed record PauseBudgetRequest(bool Paused);

/// <param name="UndoId">Null if nothing needed changing.</param>
public sealed record BudgetChanged(Guid? UndoId);

/// <summary>Only for Owners.</summary>
public static class BudgetEndpoints
{
    /// <summary>High enough for any plan in the design, and low enough that a slip of the keyboard can't cost much.</summary>
    private const decimal HighestLimit = 100;

    private const int Latest = 20;

    public static void MapBudget(this IEndpointRouteBuilder app)
    {
        var budget = app.MapGroup("/api/budget").RequireAuthorization(nameof(Role.Owner));
        budget.MapGet("", ShowAsync);
        budget.MapPut("", SetAsync);
        budget.MapPost("/pause", PauseAsync);
        budget.MapPost("/changes/{id:guid}/undo", UndoAsync);
    }

    private static async Task<BudgetDetails> ShowAsync(
        ICurrentUser user, IPriceSources sources, IPounceDatabase databases, TimeProvider clock, CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var month = new DateOnly(today.Year, today.Month, 1);

        var budget = await Budget.ReadAsync(database, cancellationToken);
        var spent = await database.BudgetUsage.Where(u => u.Scope == BudgetUsage.Total && u.Month == month).Select(u => u.SpentGbp).SingleOrDefaultAsync(cancellationToken);
        var requests = new List<SourceRequests>();
        foreach (var source in sources.Paid.OrderBy(source => source.Name, StringComparer.Ordinal))
        {
            var (start, next) = PriceSources.Period(today, source.BillingDay);
            var used = await database.SourceUsage.Where(u => u.Source == source.Key && u.PeriodStart == start).Select(u => u.Requests).SingleOrDefaultAsync(cancellationToken);
            requests.Add(new SourceRequests(source.Name, used, source.MonthlyRequests, source.FreeRequests, next));
        }
        var history = await database.BudgetChanges.Where(c => c.Scope == BudgetUsage.Total)
            .OrderByDescending(c => c.ChangedAt).ThenByDescending(c => c.Id).Take(Latest)
            .Select(c => new BudgetChangeSummary(
                c.Id, c.ChangedAt, database.Users.Any(u => u.Id == c.ChangedBy && u.LoginId == user.LoginId),
                c.OldLimitGbp, c.NewLimitGbp, c.WasPaused, c.IsPaused, c.UndoOf != null))
            .ToListAsync(cancellationToken);

        var waiting = now < budget.LimitStartsAt;
        return new BudgetDetails(
            budget.LimitAt(now), waiting ? budget.LimitGbp : null, waiting ? budget.LimitStartsAt : null, spent, month.AddMonths(1), budget.Paused, requests, history);
    }

    private static async Task<IResult> SetAsync(
        SetBudgetRequest request, ICurrentUser user, IPounceDatabase databases, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (request.Limit is < 0 or > HighestLimit || decimal.Round(request.Limit, 2) != request.Limit)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["limit"] = [$"Enter an amount from £0 to £{HighestLimit}"] });
        return await ChangeAsync(user, databases, clock, (budget, now) => budget.SetLimit(request.Limit, now), cancellationToken);
    }

    private static Task<IResult> PauseAsync(
        PauseBudgetRequest request, ICurrentUser user, IPounceDatabase databases, TimeProvider clock, CancellationToken cancellationToken) =>
        ChangeAsync(user, databases, clock, (budget, _) => budget.Paused = request.Paused, cancellationToken);

    private static Task<IResult> ChangeAsync(
        ICurrentUser user, IPounceDatabase databases, TimeProvider clock, Action<Budget, DateTimeOffset> change, CancellationToken cancellationToken) =>
        LockAsync(databases, clock, async (database, budget, now, token) =>
        {
            var (limit, paused) = (budget.LimitGbp, budget.Paused);
            change(budget, now);
            // Saving the same limit again mustn't make a higher one wait any longer.
            if ((budget.LimitGbp, budget.Paused) == (limit, paused)) return Results.Ok(new BudgetChanged(null));
            var saved = await SaveAsync(database, budget, user, limit, paused, null, now, token);
            return Results.Ok(new BudgetChanged(saved));
        }, cancellationToken);

    /// <summary>Only the newest change, by whoever made it, for a minute. Their role was checked again on the way in.</summary>
    private static Task<IResult> UndoAsync(
        Guid id, ICurrentUser user, IPounceDatabase databases, TimeProvider clock, CancellationToken cancellationToken) =>
        LockAsync(databases, clock, async (database, budget, now, token) =>
        {
            var changes = database.BudgetChanges.AsNoTracking().Where(c => c.Scope == BudgetUsage.Total);
            var mine = changes.Where(c => c.Id == id && database.Users.Any(u => u.Id == c.ChangedBy && u.LoginId == user.LoginId));
            if (await mine.SingleOrDefaultAsync(token) is not { } change) return Results.NotFound();
            // They may be asking again because the first answer got lost.
            if (await changes.AnyAsync(c => c.UndoOf == id, token)) return Results.NoContent();
            var newest = await changes.OrderByDescending(c => c.ChangedAt).ThenByDescending(c => c.Id).Select(c => c.Id).FirstAsync(token);
            if (newest != id) return Results.Problem("The budget has changed since", statusCode: StatusCodes.Status409Conflict);
            if (change.UndoOf is not null || now - change.ChangedAt >= Budget.UndoTime)
                return Results.Problem("It's too late to undo this", statusCode: StatusCodes.Status409Conflict);

            var (limit, paused) = (budget.LimitGbp, budget.Paused);
            if (change.OldLimitGbp != limit) budget.SetLimit(change.OldLimitGbp, now);
            budget.Paused = change.WasPaused;
            await SaveAsync(database, budget, user, limit, paused, id, now, token);
            return Results.NoContent();
        }, cancellationToken);

    private static async Task<Guid> SaveAsync(
        PounceContext database, Budget budget, ICurrentUser user, decimal oldLimit, bool wasPaused, Guid? undoOf, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var change = new BudgetChange
        {
            Scope = budget.Scope,
            ChangedBy = await People.AddAsync(database, user.LoginId, now, cancellationToken),
            ChangedAt = now,
            OldLimitGbp = oldLimit,
            NewLimitGbp = budget.LimitGbp,
            WasPaused = wasPaused,
            IsPaused = budget.Paused,
            UndoOf = undoOf,
        };
        database.Add(change);
        await database.SaveChangesAsync(cancellationToken);
        return change.Id;
    }

    /// <summary>Makes Owners take turns, so two changes at once can't be lost or recorded with the wrong old value.</summary>
    private static async Task<IResult> LockAsync(
        IPounceDatabase databases, TimeProvider clock, Func<PounceContext, Budget, DateTimeOffset, CancellationToken, Task<IResult>> change,
        CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        // DSQL refuses writes that clash, sometimes only at the end, so the whole transaction is tried again.
        return await database.Database.CreateExecutionStrategy().ExecuteAsync(async token =>
        {
            database.ChangeTracker.Clear();
            await using var transaction = await database.Database.BeginTransactionAsync(token);
            await database.Database.ExecuteSqlAsync($"""
                INSERT INTO pounce.budget (scope, limit_gbp, paused) VALUES ({BudgetUsage.Total}, {Budget.StartingLimitGbp}, false)
                ON CONFLICT (scope) DO NOTHING
                """, token);
            var budget = (await database.Budgets.FromSql($"SELECT * FROM pounce.budget WHERE scope = {BudgetUsage.Total} FOR UPDATE").ToListAsync(token)).Single();
            // Read once it's their turn, so the newest change always has the latest time.
            var result = await change(database, budget, clock.GetUtcNow(), token);
            await transaction.CommitAsync(token);
            return result;
        }, cancellationToken);
    }
}
