using System.Collections.Concurrent;
using System.Data;
using System.Diagnostics;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

// dotnet run -- pg | emu | dsql | sql [last migration] [hand]
// "sql" prints the migration SQL without connecting. "hand" makes the adapter use the hand-written migrations.
var mode = args.FirstOrDefault() ?? "pg";
var target = mode == "pg" ? Target.Postgres() :
#if ADAPTER
    mode == "emu" ? Target.Emulator(args.Contains("hand")) :
#else
    mode == "emu" ? Target.Emulator() :
#endif
    await Target.DsqlAsync(args.Contains("hand"));
if (mode == "sql")
{
    using var db = target.Context();
    Console.WriteLine(db.GetService<IMigrator>().GenerateScript(null, args.ElementAtOrDefault(1) is { } to and not "hand" ? to : null));
    return 0;
}
Console.WriteLine($"{target.Name}, EF Core {typeof(DbContext).Assembly.GetName().Version}");
return await new Checks(target).RunAsync();

public class Checks(Target target)
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static readonly DateOnly Month = new(2026, 12, 1);
    private readonly Guid _alice = Guid.NewGuid(), _bob = Guid.NewGuid();
    private readonly Listing _listing = new() { Id = Guid.NewGuid(), Source = "ebay", Shop = "eBay", ExternalId = "123" };
    private readonly ProductWatch _watch = new() { Id = Guid.NewGuid(), Name = "Lynx", TargetPrice = 9, ExpiresAt = Now.AddDays(90) };
    private int _failed, _retries;

    public async Task<int> RunAsync()
    {
        await ResetAsync();

        await Check("First migration applies", () => MigrateAsync("InitialCreate"));
        await Check("Rows save before the second migration", async () =>
        {
            _watch.OwnerId = _alice;
            await using var c = await OpenAsync();
            await c.ExecuteAsync("INSERT INTO listing (id, source, shop, external_id) VALUES (@Id, @Source, @Shop, @ExternalId)", _listing);
            await c.ExecuteAsync("""
                INSERT INTO product_watch (id, owner_id, name, target_price, status, expires_at)
                VALUES (@Id, @OwnerId, @Name, @TargetPrice, 0, @ExpiresAt)
                """, _watch);
            await c.ExecuteAsync("INSERT INTO watch_listing (id, owner_id, product_watch_id, listing_id) VALUES (@id, @o, @w, @l)",
                new { id = Guid.NewGuid(), o = _alice, w = _watch.Id, l = _listing.Id });
        });
        await Check("Second migration applies", () => MigrateAsync(null));
        await Check("Second migration filled in the old row", async () =>
        {
            await using var c = await OpenAsync();
            Equal(1, await c.ExecuteScalarAsync<int?>("SELECT pack_size FROM watch_listing"));
        });
        await Check("pack_size can't be null", () => Rejected("23502,23514", c =>
            c.ExecuteAsync("UPDATE watch_listing SET pack_size = NULL")));

        await Check("The database really has 3 foreign keys", async () =>
        {
            await using var c = await OpenAsync();
            Equal(3L, await c.ExecuteScalarAsync<long>("SELECT count(*) FROM pg_constraint WHERE contype = 'f'"));
        });
        await Check("Foreign key rejects a price for a missing listing", () =>
            RejectedByEf("23503", new PricePoint { ListingId = Guid.NewGuid(), CheckedAt = Now, Price = 1, Condition = "new" }));
        await Check("Unique index rejects the same listing twice", () =>
            RejectedByEf("23505", new Listing { Source = "ebay", Shop = "eBay", ExternalId = "123" }));
        await Check("Unique index rejects one owner watching a listing twice", () =>
            RejectedByEf("23505", new WatchListing { OwnerId = _alice, ProductWatchId = _watch.Id, ListingId = _listing.Id }));

        await Check("Another owner can watch the same listing, and deleting the watch cascades", async () =>
        {
            await using var db = target.Context();
            var watch = new ProductWatch { Id = Guid.NewGuid(), OwnerId = _bob, Name = "Bob's", TargetPrice = 8, ExpiresAt = Now.AddDays(90) };
            db.Add(watch);
            db.Add(new WatchListing { OwnerId = _bob, ProductWatchId = watch.Id, ListingId = _listing.Id, PackSize = 3 });
            await db.SaveChangesAsync();
            Equal(1, await db.Set<ProductWatch>().Where(w => w.OwnerId == _bob).ExecuteDeleteAsync());
            Equal(0, await db.Set<WatchListing>().CountAsync(w => w.OwnerId == _bob));
        });

        await Check("Lowest price in 90 days, with delivery (EF Core)", async () =>
        {
            await using var db = target.Context();
            db.AddRange(Price(100, 5m), Price(80, 10m, 2m), Price(30, 11m), Price(1, 14m));
            await db.SaveChangesAsync();
            var since = Now.AddDays(-90);
            var lowest = await (
                from w in db.Set<WatchListing>()
                join p in db.Set<PricePoint>() on w.ListingId equals p.ListingId
                where w.OwnerId == _alice && p.CheckedAt >= since
                group p by w.ListingId into g
                select new { g.Key, Lowest = g.Min(p => p.Price + (p.Delivery ?? 0)) }).SingleAsync();
            Equal(11m, lowest.Lowest);
        });
        await Check("Lowest price in 90 days (Dapper)", async () =>
        {
            await using var c = await OpenAsync();
            Equal(11m, await c.ExecuteScalarAsync<decimal>("""
                SELECT min(p.price + coalesce(p.delivery, 0))
                FROM   watch_listing w JOIN price_point p ON p.listing_id = w.listing_id
                WHERE  w.owner_id = @owner AND p.checked_at >= @since
                """, new { owner = _alice, since = Now.AddDays(-90) }));
        });

        await Check("Budget: 30 requests at once, only the 10 that fit succeed", async () =>
        {
            await SetBudgetAsync(platform: 0.10m, source: 1m);
            var clock = Stopwatch.StartNew();
            var open = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => OpenAsync()));
            foreach (var c in open) await c.DisposeAsync();
            var connecting = clock.ElapsedMilliseconds;
            var times = new ConcurrentBag<long>();
            var results = await Task.WhenAll(Enumerable.Range(0, 30).Select(async _ =>
            {
                var one = Stopwatch.StartNew();
                var ok = await ReserveAsync(0.01m);
                times.Add(one.ElapsedMilliseconds);
                return ok;
            }));
            Console.WriteLine($"       opening 10 connections: {connecting} ms; reservations: median {times.Order().ElementAt(15)} ms, slowest {times.Max()} ms");
            Equal(10, results.Count(ok => ok));
            Equal((0.10m, 0.10m), await SpentAsync());
        });
        Console.WriteLine($"       write conflicts retried: {_retries}");
        await Check("Budget: a refusal by the source also undoes the platform's reservation", async () =>
        {
            await SetBudgetAsync(platform: 1m, source: 0.005m);
            Equal(false, await ReserveAsync(0.01m));
            Equal((0m, 0m), await SpentAsync());
        });
        await Check("Budget: no row for the month means no request", async () =>
        {
            await using (var c = await OpenAsync()) await c.ExecuteAsync("DELETE FROM budget_usage");
            Equal(false, await ReserveAsync(0.01m));
        });

        await Check("Second migration can be run again after a part-failure", async () =>
        {
            if (!target.IsDsql) { Console.Write("(not needed: migrations are atomic) "); return; }
            await using (var c = await OpenAsync())
                await c.ExecuteAsync("""DELETE FROM "__EFMigrationsHistory" WHERE "MigrationId" LIKE '%AddPackSizeAndBudget'""");
            await MigrateAsync(null);
        });
        await Check("Unique index on active rows only", async () =>
        {
            await using var c = await OpenAsync();
            await c.ExecuteAsync("CREATE TABLE probe (id int PRIMARY KEY, listing int NOT NULL, deleted_at timestamptz)");
            await c.ExecuteAsync($"CREATE UNIQUE INDEX {(target.IsDsql ? "ASYNC " : "")}ux_probe ON probe (listing) WHERE deleted_at IS NULL");
            await WaitForJobsAsync(c);
            await c.ExecuteAsync("INSERT INTO probe VALUES (1, 1, now()), (2, 1, NULL)");
            await Rejected("23505", x => x.ExecuteAsync("INSERT INTO probe VALUES (3, 1, NULL)"));
        });

        Console.WriteLine(_failed == 0 ? "All checks passed" : $"{_failed} failed");
        return _failed;
    }

    private PricePoint Price(int daysAgo, decimal price, decimal? delivery = null) => new()
        { ListingId = _listing.Id, CheckedAt = Now.AddDays(-daysAgo), Price = price, Delivery = delivery, InStock = true, Condition = "new" };

    /// <summary>The design's budget SQL: reserve for the platform and the source together, or not at all.</summary>
    private async Task<bool> ReserveAsync(decimal cost)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var c = await OpenAsync();
                await using var tx = await c.BeginTransactionAsync(
                    target.IsDsql ? IsolationLevel.RepeatableRead : IsolationLevel.ReadCommitted);
                foreach (var scope in new[] { "platform", "ebay" })
                {
                    var rows = await c.ExecuteAsync("""
                        UPDATE budget_usage
                        SET    spent_gbp = spent_gbp + @cost
                        WHERE  scope = @scope AND month = @month
                          AND  spent_gbp + @cost <= limit_gbp
                        """, new { cost, scope, month = Month }, tx);
                    if (rows == 0) { await tx.RollbackAsync(); return false; }
                }
                await tx.CommitAsync();
                return true; // only now is it safe to make the paid request
            }
            catch (PostgresException e) when (e.SqlState == "40001" && attempt < 50)
            {
                Interlocked.Increment(ref _retries);
                await Task.Delay(Random.Shared.Next(10, 50 * Math.Min(attempt, 10)));
            }
        }
    }

    private async Task SetBudgetAsync(decimal platform, decimal source)
    {
        await using var c = await OpenAsync();
        await c.ExecuteAsync("DELETE FROM budget_usage");
        await c.ExecuteAsync("INSERT INTO budget_usage VALUES ('platform', @Month, @platform, 0), ('ebay', @Month, @source, 0)",
            new { Month, platform, source });
    }

    private async Task<(decimal, decimal)> SpentAsync()
    {
        await using var c = await OpenAsync();
        return await c.QuerySingleAsync<(decimal, decimal)>("""
            SELECT (SELECT spent_gbp FROM budget_usage WHERE scope = 'platform'),
                   (SELECT spent_gbp FROM budget_usage WHERE scope = 'ebay')
            """);
    }

    private async Task MigrateAsync(string? to)
    {
        await using (var db = target.Context()) await db.GetService<IMigrator>().MigrateAsync(to);
        await using var c = await OpenAsync();
        await WaitForJobsAsync(c);
    }

    /// <summary>DSQL builds indexes and validates constraints in the background.</summary>
    private async Task WaitForJobsAsync(NpgsqlConnection c)
    {
        if (!target.IsDsql) return;
        for (var i = 0; i < 60; i++, await Task.Delay(1000))
        {
            var jobs = (await c.QueryAsync<(string Status, string? Details)>("SELECT status, details FROM sys.jobs")).ToList();
            if (jobs.FirstOrDefault(j => j.Status == "failed") is { Status: not null } bad) throw new Exception($"Job failed: {bad.Details}");
            if (jobs.All(j => j.Status is "completed" or "cancelled")) return;
        }
        throw new TimeoutException("Background jobs didn't finish in 60 seconds");
    }

    private async Task ResetAsync()
    {
        await using var c = await OpenAsync();
        foreach (var t in new[] { "probe", "budget_usage", "price_point", "watch_listing", "listing", "product_watch", "\"__EFMigrationsHistory\"" })
            await c.ExecuteAsync($"DROP TABLE IF EXISTS {t}");
    }

    private async Task<NpgsqlConnection> OpenAsync()
    {
        var c = target.Connect();
        await c.OpenAsync();
        return c;
    }

    private Task RejectedByEf(string sqlState, object entity) => Rejected(sqlState, async _ =>
    {
        await using var db = target.Context();
        db.Add(entity);
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException e) when (e.InnerException is PostgresException p) { throw p; }
    });

    private async Task Rejected(string sqlStates, Func<NpgsqlConnection, Task> action)
    {
        await using var c = await OpenAsync();
        try { await action(c); }
        catch (PostgresException e) when (sqlStates.Split(',').Contains(e.SqlState)) { return; }
        throw new Exception($"Expected error {sqlStates}, but it was accepted");
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!Equals(expected, actual)) throw new Exception($"Expected {expected}, got {actual}");
    }

    private async Task Check(string name, Func<Task> action)
    {
        var started = DateTime.UtcNow;
        try
        {
            await action();
            Console.WriteLine($"PASS   {name} ({(DateTime.UtcNow - started).TotalMilliseconds:0} ms)");
        }
        catch (Exception e)
        {
            _failed++;
            var root = e.GetBaseException();
            Console.WriteLine($"FAIL   {name}\n       {root.GetType().Name}: {root.Message.ReplaceLineEndings(" ")}");
        }
    }
}
