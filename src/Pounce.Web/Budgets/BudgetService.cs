using System.Net;

namespace Pounce.Web.Budgets;

/// <param name="Limit">What applies now.</param>
/// <param name="NextLimit">A higher limit that hasn't started yet. Null if there isn't one.</param>
/// <param name="ResetsOn">The first day of next month, in UTC.</param>
/// <param name="History">The latest changes, newest first.</param>
public sealed record BudgetDetails(
    decimal Limit, decimal? NextLimit, DateTimeOffset? NextLimitStartsAt, decimal Spent, DateOnly ResetsOn, bool Paused,
    IReadOnlyList<SourceRequests> Sources, IReadOnlyList<BudgetChange> History);

/// <param name="Most">The most requests in a billing period. Null means there's no limit.</param>
public sealed record SourceRequests(string Name, int Used, int? Most, int Free, DateOnly ResetsOn);

public sealed record BudgetChange(
    Guid Id, DateTimeOffset ChangedAt, bool ByYou, decimal OldLimit, decimal NewLimit, bool WasPaused, bool IsPaused, bool IsUndo);

/// <param name="UndoId">Null if nothing needed changing.</param>
public sealed record BudgetChanged(Guid? UndoId);

/// <summary>Only Owners get answers. The API checks that itself.</summary>
public interface IBudgetService
{
    /// <returns>The budget, or null and whether that's because they aren't an Owner.</returns>
    Task<(BudgetDetails? Budget, bool Refused)> ShowAsync();

    /// <returns>Null if there was no clear answer. Trying again is safe.</returns>
    Task<BudgetChanged?> SetAsync(decimal limit);

    /// <returns>Null if there was no clear answer. Trying again is safe.</returns>
    Task<BudgetChanged?> PauseAsync(bool paused);

    /// <returns>False if it's too late or the budget has changed since. Null if there was no clear answer.</returns>
    Task<bool?> UndoAsync(Guid change);
}

public sealed class BudgetService(HttpClient api) : IBudgetService
{
    public async Task<(BudgetDetails? Budget, bool Refused)> ShowAsync()
    {
        var (status, budget) = await api.TryAskAsync<BudgetDetails>(HttpMethod.Get, "api/budget");
        return (budget, status is HttpStatusCode.Forbidden);
    }

    public async Task<BudgetChanged?> SetAsync(decimal limit) =>
        (await api.TryAskAsync<BudgetChanged>(HttpMethod.Put, "api/budget", new { limit })).Found;

    public async Task<BudgetChanged?> PauseAsync(bool paused) =>
        (await api.TryAskAsync<BudgetChanged>(HttpMethod.Post, "api/budget/pause", new { paused })).Found;

    public async Task<bool?> UndoAsync(Guid change) => await api.TrySendAsync(HttpMethod.Post, $"api/budget/changes/{change}/undo") switch
    {
        HttpStatusCode.NoContent => true,
        HttpStatusCode.NotFound or HttpStatusCode.Conflict => false,
        _ => null,
    };
}
