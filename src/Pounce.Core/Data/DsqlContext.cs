#pragma warning disable EF1001 // The history class is internal provider code. Recheck it on every EF Core upgrade.
using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL.Migrations.Internal;

namespace Pounce.Core.Data;

/// <summary>Aurora DSQL, used on AWS. It's close to PostgreSQL, and this class covers the differences.</summary>
public sealed class DsqlContext : PounceContext
{
    public DsqlContext(DbContextOptions<DsqlContext> options) : base(options) =>
        // DSQL has no SAVEPOINT, which EF Core otherwise uses to save inside a transaction.
        Database.AutoSavepointsEnabled = false;

    public static DbContextOptions<DsqlContext> Options(NpgsqlConnection connection) =>
        new DbContextOptionsBuilder<DsqlContext>()
            // DSQL refuses a write that clashes with another, and expects it to be tried again.
            .UseNpgsql(connection, contextOwnsConnection: true, npgsql => npgsql.EnableRetryOnFailure(10, TimeSpan.FromSeconds(2), null))
            .ReplaceService<IHistoryRepository, HistoryWithoutLocks>()
            .AddInterceptors(new OnlyIsolationLevel())
            .Options;

    /// <summary>DSQL has no LOCK TABLE, so nothing stops two migrations running at once. Never start two.</summary>
    private sealed class HistoryWithoutLocks(HistoryRepositoryDependencies dependencies) : NpgsqlHistoryRepository(dependencies)
    {
        public override IMigrationsDatabaseLock AcquireDatabaseLock() => new NoLock(this);

        public override Task<IMigrationsDatabaseLock> AcquireDatabaseLockAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(AcquireDatabaseLock());

        private sealed record NoLock(IHistoryRepository HistoryRepository) : IMigrationsDatabaseLock
        {
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    /// <summary>DSQL only accepts REPEATABLE READ, and Npgsql asks for READ COMMITTED.</summary>
    private sealed class OnlyIsolationLevel : DbTransactionInterceptor
    {
        public override InterceptionResult<DbTransaction> TransactionStarting(
            DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result) =>
            InterceptionResult<DbTransaction>.SuppressWithResult(connection.BeginTransaction(IsolationLevel.RepeatableRead));

        public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result,
            CancellationToken cancellationToken = default) =>
            InterceptionResult<DbTransaction>.SuppressWithResult(
                await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken));
    }
}
