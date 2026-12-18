#pragma warning disable EF1001 // the history repository is internal provider API
using Amazon.AuroraDsql.Npgsql;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL.Migrations.Internal;
#if ADAPTER
using Amazon.AuroraDsql.EntityFrameworkCore.Extensions;
#endif

/// <summary>A database to test: how to connect, and how to make an EF context for it.</summary>
public record Target(string Name, bool IsDsql, Func<NpgsqlConnection> Connect, Func<SpikeContext> Context)
{
    public const string LocalPostgres = "Host=127.0.0.1;Port=54329;Username=postgres;Database=postgres";

    public static Target Postgres()
    {
        var source = NpgsqlDataSource.Create(LocalPostgres);
        return new("PostgreSQL", false, source.CreateConnection, () => new PostgresContext(
            new DbContextOptionsBuilder<PostgresContext>()
                .UseNpgsql(source, o => o.EnableRetryOnFailure()).Options));
    }

    public static async Task<Target> DsqlAsync(bool handWritten)
    {
        var host = Environment.GetEnvironmentVariable("DSQL_HOST")
            ?? throw new InvalidOperationException("Set DSQL_HOST to the cluster endpoint.");
        var source = await DsqlDataSource.CreateAsync(new DsqlConfig
        {
            Host = host, Profile = Environment.GetEnvironmentVariable("AWS_PROFILE"),
        });
#if ADAPTER
        // The adapter rewrites ordinary PostgreSQL migrations as it runs them. It can also run the hand-written ones.
        if (handWritten)
            return new("DSQL through the AWS adapter, hand-written migrations", true, source.CreateConnection, () => new DsqlContext(
                new DbContextOptionsBuilder<DsqlContext>().UseDsql(source).Options));
        return new("DSQL through the AWS adapter", true, source.CreateConnection, () => new PostgresContext(
            new DbContextOptionsBuilder<PostgresContext>().UseDsql(source).Options));
#else
        return new("DSQL through standard EF Core", true, source.CreateConnection, () => new DsqlContext(
            new DbContextOptionsBuilder<DsqlContext>()
                .UseNpgsql(source.CreateConnection(), contextOwnsConnection: true,
                    o => o.EnableRetryOnFailure(10, TimeSpan.FromSeconds(2), null))
                .ReplaceService<IHistoryRepository, DsqlHistoryRepository>().Options));
#endif
    }
}

#if !ADAPTER
/// <summary>DSQL has no LOCK TABLE, which EF Core uses to stop two migrations running at once.</summary>
public class DsqlHistoryRepository(HistoryRepositoryDependencies d) : NpgsqlHistoryRepository(d)
{
    public override IMigrationsDatabaseLock AcquireDatabaseLock() => new NoLock(this);
    public override Task<IMigrationsDatabaseLock> AcquireDatabaseLockAsync(CancellationToken ct = default) =>
        Task.FromResult<IMigrationsDatabaseLock>(new NoLock(this));

    private sealed record NoLock(IHistoryRepository HistoryRepository) : IMigrationsDatabaseLock
    {
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

// Used by "dotnet ef migrations add". They never connect.
public class PostgresDesign : IDesignTimeDbContextFactory<PostgresContext>
{
    public PostgresContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<PostgresContext>().UseNpgsql(Target.LocalPostgres).Options);
}
public class DsqlDesign : IDesignTimeDbContextFactory<DsqlContext>
{
    public DsqlContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<DsqlContext>().UseNpgsql(Target.LocalPostgres).Options);
}
#endif
