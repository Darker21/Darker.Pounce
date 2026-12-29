using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pounce.Core.Data;
using Testcontainers.PostgreSql;

namespace Pounce.Tests.Data;

/// <summary>A throwaway database in Docker, with Pounce's tables in it.</summary>
public abstract class TestDatabase : IPounceDatabase, IAsyncLifetime
{
    protected abstract IContainer Container { get; }
    protected abstract PounceContext Connect();

    public Task<PounceContext> ConnectAsync(CancellationToken cancellationToken) => Task.FromResult(Connect());

    public async ValueTask InitializeAsync()
    {
        await Container.StartAsync();
        await using var database = Connect();
        for (var tries = 1; !await database.Database.CanConnectAsync(); tries++)
        {
            if (tries == 60) throw new TimeoutException("The test database didn't start");
            await Task.Delay(500);
        }
        await database.Database.MigrateAsync();
    }

    public async Task EmptyAsync()
    {
        await using var database = Connect();
        await database.NotificationDeliveries.ExecuteDeleteAsync();
        await database.WatchDestinations.ExecuteDeleteAsync();
        await database.NotificationDestinations.ExecuteDeleteAsync();
        await database.NotificationBrowsers.ExecuteDeleteAsync();
        await database.WatchRequests.ExecuteDeleteAsync();
        await database.WatchListings.ExecuteDeleteAsync();
        await database.Alerts.ExecuteDeleteAsync();
        await database.WatchPauses.ExecuteDeleteAsync();
        await database.ProductWatches.ExecuteDeleteAsync();
        await database.Users.ExecuteDeleteAsync();
        await database.BudgetUsage.ExecuteDeleteAsync();
        await database.BudgetChanges.ExecuteDeleteAsync();
        await database.Budgets.ExecuteDeleteAsync();
        await database.SourceUsage.ExecuteDeleteAsync();
        await database.PricePoints.ExecuteDeleteAsync();
        await database.Listings.ExecuteDeleteAsync();
        await database.Shops.ExecuteDeleteAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await Container.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}

public sealed class PostgresTestDatabase : TestDatabase
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:18").Build();

    protected override IContainer Container => _container;
    protected override PounceContext Connect() => new PostgresContext(PostgresContext.Options(_container.GetConnectionString()));
}

/// <summary>
/// A third-party copy of DSQL, pinned to the version compared with the real one in docs/findings/database.md.
/// It can't check signing in to AWS, and it builds indexes at once.
/// </summary>
public sealed class DsqlTestDatabase : TestDatabase
{
    protected override IContainer Container { get; } = new ContainerBuilder(
            "ghcr.io/dreamescaper/dsql-emulator@sha256:cca8369d60a294190ded14b31d81c8290e409e25d13d04e509c7b0ecf46b9316")
        .WithPortBinding(5432, assignRandomHostPort: true)
        .Build();

    protected override PounceContext Connect() => ConnectAs("admin");

    public PounceContext ConnectAs(string user) => new DsqlContext(DsqlContext.Options(new NpgsqlConnection(
        $"Host={Container.Hostname};Port={Container.GetMappedPublicPort(5432)};Username={user};Password=unused;" +
        "Database=postgres;SSL Mode=Require;No Reset On Close=true")));
}
