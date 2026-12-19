using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Pounce.Core.Data;

namespace Pounce.Tests.Data;

/// <summary>The local copy of DSQL can't link AWS roles, so that step is only run on the real one.</summary>
public sealed class DsqlSetupTests(DsqlTestDatabase database) : IClassFixture<DsqlTestDatabase>
{
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    private Task SetUpAsync() => new DatabaseSetup(database, NullLogger<DatabaseSetup>.Instance).RunAsync([], Stop);

    [Fact]
    public async Task Setup_creates_the_tables_and_can_run_again()
    {
        await using var admin = await database.ConnectAsync(Stop);
        await admin.Database.ExecuteSqlAsync($"DROP SCHEMA pounce CASCADE", Stop);
        await admin.Database.ExecuteSqlAsync($"DELETE FROM \"__EFMigrationsHistory\"", Stop);

        await SetUpAsync();
        await SetUpAsync();

        Assert.Empty(await admin.Database.GetPendingMigrationsAsync(Stop));
        Assert.Equal(0, await admin.Shops.CountAsync(Stop));
    }

    [Fact]
    public async Task App_can_change_rows_but_not_tables()
    {
        await SetUpAsync();
        await using var app = database.ConnectAs(DatabaseSetup.AppUser);

        var shop = new Shop { Name = "Test shop", Source = "test", ExternalId = "shop" };
        app.Add(shop);
        await app.SaveChangesAsync(Stop);
        shop.Name = "New name";
        await app.SaveChangesAsync(Stop);
        Assert.Equal("New name", (await app.Shops.AsNoTracking().SingleAsync(Stop)).Name);
        app.Remove(shop);
        await app.SaveChangesAsync(Stop);

        await RefusedAsync(app, $"DROP TABLE pounce.price_point");
        await RefusedAsync(app, $"ALTER TABLE pounce.shop ADD COLUMN extra text");
        // Ask about creating tables rather than trying it, because the local copy refuses that whatever the user's rights.
        Assert.False(await app.Database.SqlQuery<bool>($"SELECT has_schema_privilege('pounce', 'CREATE') AS \"Value\"").SingleAsync(Stop));
    }

    [Fact]
    public async Task Setup_fails_if_a_check_never_finished()
    {
        await using var admin = await database.ConnectAsync(Stop);
        await admin.Database.ExecuteSqlAsync($"ALTER TABLE pounce.shop ADD CONSTRAINT ck_unfinished CHECK (name <> '') NOT VALID", Stop);
        try
        {
            Assert.Contains("ck_unfinished", (await Assert.ThrowsAsync<InvalidOperationException>(SetUpAsync)).Message);
        }
        finally
        {
            await admin.Database.ExecuteSqlAsync($"ALTER TABLE pounce.shop DROP CONSTRAINT ck_unfinished", Stop);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("pounce")]
    [InlineData("arn:aws:iam::111111111111:user/someone")]
    [InlineData("arn:aws:iam::111111111111:role/app'; DROP TABLE pounce.shop; --")]
    [InlineData("arn:aws:iam::111111111111:role/app\n")]
    public async Task Anything_but_an_aws_role_is_refused(string role)
    {
        var setup = new DatabaseSetup(database, NullLogger<DatabaseSetup>.Instance);

        await Assert.ThrowsAsync<ArgumentException>(() => setup.RunAsync([role], Stop));
    }

    private static async Task RefusedAsync(PounceContext app, FormattableString command) =>
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege,
            (await Assert.ThrowsAsync<PostgresException>(() => app.Database.ExecuteSqlAsync(command, Stop))).SqlState);
}

public sealed class PostgresSetupTests(PostgresTestDatabase database) : IClassFixture<PostgresTestDatabase>
{
    [Fact]
    public async Task Home_only_needs_the_tables()
    {
        var stop = TestContext.Current.CancellationToken;
        await using var connected = await database.ConnectAsync(stop);
        await connected.Database.ExecuteSqlAsync($"DROP SCHEMA pounce CASCADE", stop);
        await connected.Database.ExecuteSqlAsync($"DELETE FROM \"__EFMigrationsHistory\"", stop);

        await new DatabaseSetup(database, NullLogger<DatabaseSetup>.Instance).RunAsync([], stop);

        Assert.Empty(await connected.Database.GetPendingMigrationsAsync(stop));
    }
}
