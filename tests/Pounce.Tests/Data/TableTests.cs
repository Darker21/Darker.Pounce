using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Npgsql;
using Pounce.Core.Data;
using Pounce.Core.Data.Migrations.Dsql;
using Pounce.Core.Sources;

namespace Pounce.Tests.Data;

public sealed class PostgresTableTests(PostgresTestDatabase database) : TableTests(database), IClassFixture<PostgresTestDatabase>;

public sealed class DsqlTableTests(DsqlTestDatabase database) : TableTests(database), IClassFixture<DsqlTestDatabase>
{
    [Fact]
    public async Task Half_finished_migration_can_run_again()
    {
        await using var connected = await ConnectAsync();
        await connected.Database.ExecuteSqlAsync($"DROP INDEX pounce.ix_listing_shop_id", Stop);
        await connected.Database.ExecuteSqlAsync($"DELETE FROM \"__EFMigrationsHistory\"", Stop);

        await connected.Database.MigrateAsync(Stop);

        Assert.Empty(await connected.Database.GetPendingMigrationsAsync(Stop));
        Assert.Contains("ix_listing_shop_id", await NamesOfIndexesAsync(connected));
    }

    [Fact]
    public async Task Requests_since_canopys_new_billing_month_are_carried_over()
    {
        await using var connected = await ConnectAsync();
        connected.Add(new SourceUsage { Source = "canopy", PeriodStart = new(2026, 12, 1), Requests = 152 });
        await connected.SaveChangesAsync(Stop);
        var carryOver = Assert.IsType<SqlOperation>(Assert.Single(new CanopyBillingDay().UpOperations));

        // Twice, because a deployment that fails half way runs it again.
        await connected.Database.ExecuteSqlRawAsync(carryOver.Sql, Stop);
        await connected.Database.ExecuteSqlRawAsync(carryOver.Sql, Stop);

        var (start, _) = PriceSources.Period(new(2026, 12, 29), new Canopy(new HttpClient(), "key").BillingDay);
        Assert.Equal(52, (await connected.SourceUsage.SingleAsync(u => u.PeriodStart == start, Stop)).Requests);
    }
}

/// <summary>The same checks on both databases, because DSQL's tables are written by hand.</summary>
public abstract class TableTests(TestDatabase database) : IAsyncLifetime
{
    protected static CancellationToken Stop => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => new(database.EmptyAsync());
    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    protected Task<PounceContext> ConnectAsync() => database.ConnectAsync(Stop);

    protected static async Task<List<string>> NamesOfIndexesAsync(PounceContext connected) =>
        await connected.Database.SqlQuery<string>($"SELECT indexname::text AS \"Value\" FROM pg_indexes WHERE schemaname = 'pounce'").ToListAsync(Stop);

    [Fact]
    public async Task Migrations_are_up_to_date_with_the_code()
    {
        await using var connected = await ConnectAsync();

        Assert.False(connected.Database.HasPendingModelChanges(), "Add a migration for both databases");
    }

    [Fact]
    public async Task Tables_match_the_code()
    {
        await using var connected = await ConnectAsync();
        var tables = connected.GetService<IDesignTimeModel>().Model.GetRelationalModel().Tables.ToList();

        var columns = await connected.Database.SqlQuery<string>($"""
            SELECT c.relname || '.' || a.attname || ' ' || format_type(a.atttypid, a.atttypmod) || CASE WHEN a.attnotnull THEN '' ELSE ' null' END AS "Value"
            FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'pounce' AND c.relkind = 'r' AND a.attnum > 0 AND NOT a.attisdropped
            """).ToListAsync(Stop);
        Assert.Equal(
            tables.SelectMany(t => t.Columns.Select(c => $"{t.Name}.{c.Name} {c.StoreType}{(c.IsNullable ? " null" : "")}")).Order(),
            columns.Order());

        var indexes = tables.SelectMany(t => t.Indexes.Select(i => i.Name).Concat(t.UniqueConstraints.Select(u => u.Name)));
        Assert.Equal(indexes.Order(), (await NamesOfIndexesAsync(connected)).Order());
    }

    [Fact]
    public async Task Newer_migrations_keep_the_rows_already_there()
    {
        await using var connected = await ConnectAsync();
        var first = connected.Database.GetMigrations().First();
        await connected.GetService<IMigrator>().MigrateAsync(first, Stop);
        var (shop, listing) = (Guid.NewGuid(), Guid.NewGuid());
        await connected.Database.ExecuteSqlAsync(
            $"INSERT INTO pounce.shop (id, name, source, external_id, enabled) VALUES ({shop}, 'Test shop', 'test', 'shop', true)", Stop);
        await connected.Database.ExecuteSqlAsync(
            $"INSERT INTO pounce.listing (id, shop_id, source, external_id) VALUES ({listing}, {shop}, 'test', '1')", Stop);

        await connected.Database.MigrateAsync(Stop);

        Assert.Equal(listing, (await connected.Listings.SingleAsync(Stop)).Id);
    }

    [Fact]
    public async Task Price_is_saved_and_read_back_exactly()
    {
        var listing = Listing(Shop());
        var price = new PricePoint
        {
            ListingId = listing.Id,
            CheckedAt = new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero),
            Price = 1234.56m,
            Currency = "GBP",
            Condition = Condition.Refurbished,
        };
        await SaveAsync(listing, price);

        await using var connected = await ConnectAsync();
        var saved = await connected.PricePoints.SingleAsync(Stop);

        Assert.Equivalent(price, saved, strict: true);
        Assert.Null(saved.Delivery);
        Assert.Null(saved.InStock);
    }

    [Fact]
    public async Task Same_listing_cannot_be_added_twice()
    {
        var shop = Shop();
        await SaveAsync(Listing(shop));

        await RefusedAsync(PostgresErrorCodes.UniqueViolation, new Listing { ShopId = shop.Id, Source = "test", ExternalId = "1" });
    }

    [Fact]
    public async Task Price_needs_a_listing() =>
        await RefusedAsync(PostgresErrorCodes.ForeignKeyViolation,
            new PricePoint { ListingId = Guid.NewGuid(), CheckedAt = DateTimeOffset.UtcNow, Price = 1, Currency = "GBP", Condition = Condition.New });

    private static Shop Shop() => new() { Name = "Test shop", Source = "test", ExternalId = "shop" };

    private static Listing Listing(Shop shop) => new() { Shop = shop, ShopId = shop.Id, Source = "test", ExternalId = "1" };

    private async Task SaveAsync(params object[] rows)
    {
        await using var connected = await ConnectAsync();
        connected.AddRange(rows);
        await connected.SaveChangesAsync(Stop);
    }

    private async Task RefusedAsync(string code, object row)
    {
        var problem = await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(row));
        Assert.Equal(code, Assert.IsType<PostgresException>(problem.InnerException).SqlState);
    }
}
