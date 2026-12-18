#pragma warning disable EF1001 // the history repository is internal provider API
using System.Data;
using System.Data.Common;
using System.Reflection;
using Amazon.AuroraDsql.Npgsql;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL.Migrations.Internal;
#if ADAPTER
using Amazon.AuroraDsql.EntityFrameworkCore.Extensions;
#endif

/// <summary>A database to test: how to connect, and how to make an EF context for it.</summary>
public record Target(string Name, bool IsDsql, Func<NpgsqlConnection> Connect, Func<SpikeContext> Context)
{
    public const string LocalPostgres = "Host=127.0.0.1;Port=54329;Username=postgres;Database=postgres";
    private const string EmulatorConnection =
        "Host=127.0.0.1;Port=54330;Username=admin;Password=unused;Database=postgres;SSL Mode=Require;No Reset On Close=true";

    public static Target Postgres()
    {
        var source = NpgsqlDataSource.Create(LocalPostgres);
        return new("PostgreSQL", false, source.CreateConnection, () => new PostgresContext(
            new DbContextOptionsBuilder<PostgresContext>()
                .UseNpgsql(source, o => o.EnableRetryOnFailure()).Options));
    }

#if !ADAPTER
    /// <summary>The local emulator. It needs TLS and any password, and can't check AWS sign-in.</summary>
    public static Target Emulator() => StandardEf("DSQL emulator through standard EF Core", NpgsqlDataSource.Create(EmulatorConnection).CreateConnection);

    private static Target StandardEf(string name, Func<NpgsqlConnection> connect) => new(name, true, connect, () => new DsqlContext(
        new DbContextOptionsBuilder<DsqlContext>()
            .UseNpgsql(connect(), contextOwnsConnection: true, o => o.EnableRetryOnFailure(10, TimeSpan.FromSeconds(2), null))
            .ReplaceService<IHistoryRepository, DsqlHistoryRepository>()
            .AddInterceptors(new RepeatableReadInterceptor()).Options));
#else
    // The adapter gives every Guid key a database default, which these migrations' snapshots don't record.
    private static void AllowIdDefaults(WarningsConfigurationBuilder w) => w.Ignore(RelationalEventId.PendingModelChangesWarning);

    /// <summary>The adapter only accepts real clusters, so this builds its internal data source by reflection.</summary>
    public static Target Emulator(bool handWritten)
    {
        var source = NpgsqlDataSource.Create(EmulatorConnection);
        var wrapper = typeof(DsqlDbContextOptionsExtensions).Assembly
            .GetType("Amazon.AuroraDsql.EntityFrameworkCore.Infrastructure.DsqlWrappingDataSource", true)!;
        var services = new ServiceCollection()
            .AddSingleton((DbDataSource)Activator.CreateInstance(wrapper,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, [source, null], null)!)
            .BuildServiceProvider();
        return handWritten
            ? new("DSQL emulator through the AWS adapter, hand-written migrations", true, source.CreateConnection, () =>
                new DsqlContext(new DbContextOptionsBuilder<DsqlContext>().UseDsql(services).ConfigureWarnings(AllowIdDefaults).Options))
            : new("DSQL emulator through the AWS adapter", true, source.CreateConnection, () =>
                new PostgresContext(new DbContextOptionsBuilder<PostgresContext>().UseDsql(services).ConfigureWarnings(AllowIdDefaults).Options));
    }
#endif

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
                new DbContextOptionsBuilder<DsqlContext>().UseDsql(source).ConfigureWarnings(AllowIdDefaults).Options));
        return new("DSQL through the AWS adapter", true, source.CreateConnection, () => new PostgresContext(
            new DbContextOptionsBuilder<PostgresContext>().UseDsql(source).ConfigureWarnings(AllowIdDefaults).Options));
#else
        return StandardEf("DSQL through standard EF Core", source.CreateConnection);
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

/// <summary>DSQL only has one isolation level, and refuses the READ COMMITTED that Npgsql asks for by default.</summary>
public class RepeatableReadInterceptor : DbTransactionInterceptor
{
    public override InterceptionResult<DbTransaction> TransactionStarting(
        DbConnection c, TransactionStartingEventData e, InterceptionResult<DbTransaction> r) =>
        InterceptionResult<DbTransaction>.SuppressWithResult(c.BeginTransaction(IsolationLevel.RepeatableRead));

    public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
        DbConnection c, TransactionStartingEventData e, InterceptionResult<DbTransaction> r, CancellationToken ct = default) =>
        InterceptionResult<DbTransaction>.SuppressWithResult(await c.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct));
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
