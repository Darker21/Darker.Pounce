using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Pounce.Core.Telemetry;

namespace Pounce.Core.Data;

/// <summary>
/// Brings the tables up to date, and on DSQL creates the user the app signs in as. It's safe to run again.
/// DSQL can't lock its tables, so never run two at once.
/// </summary>
public sealed partial class DatabaseSetup(IPounceDatabase databases, ILogger<DatabaseSetup> logger)
{
    /// <summary>Can read and write rows but not change tables.</summary>
    public const string AppUser = "pounce";

    /// <param name="awsRoles">The AWS roles that may sign in as <see cref="AppUser"/>. Nothing here removes one that's no longer listed.</param>
    public async Task RunAsync(IReadOnlyCollection<string> awsRoles, CancellationToken cancellationToken)
    {
        if (awsRoles.FirstOrDefault(role => !AwsRole().IsMatch(role)) is { } wrong)
            throw new ArgumentException($"Not an AWS role: {wrong}", nameof(awsRoles));

        using var step = PounceTelemetry.Source.StartActivity("database setup", ActivityKind.Consumer);
        await using var database = await databases.ConnectAsync(cancellationToken);
        var waiting = (await database.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
        await database.Database.MigrateAsync(cancellationToken);
        logger.LogInformation("Applied {Count} migrations: {Migrations}", waiting.Count, string.Join(", ", waiting));

        // At home, the app uses the same user as this.
        if (database is not DsqlContext) return;

        await WaitForBackgroundWorkAsync(database, cancellationToken);
        await AddAppUserAsync(database, cancellationToken);
        if (awsRoles.Count > 0) await LinkAsync(database, awsRoles, cancellationToken);
    }

    /// <summary>DSQL builds indexes and checks constraints after the migration has finished.</summary>
    private static async Task WaitForBackgroundWorkAsync(PounceContext database, CancellationToken cancellationToken)
    {
        while (await AnyAsync(database, $"SELECT 1 AS \"Value\" FROM sys.jobs WHERE status IN ('submitted', 'processing') AND job_type <> 'DROP'", cancellationToken))
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);

        // Looks at the result rather than the job, because DSQL forgets a failed job after 30 minutes.
        var broken = await database.Database.SqlQuery<string>($"""
            SELECT c.relname::text AS "Value" FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = {PounceContext.Schema} AND NOT i.indisvalid
            UNION ALL
            SELECT k.conname::text FROM pg_constraint k JOIN pg_namespace n ON n.oid = k.connamespace
            WHERE n.nspname = {PounceContext.Schema} AND NOT k.convalidated
            """).ToListAsync(cancellationToken);
        if (broken.Count > 0)
            throw new InvalidOperationException($"These indexes or constraints aren't usable, so fix them by hand: {string.Join(", ", broken)}");
    }

    private static async Task AddAppUserAsync(PounceContext database, CancellationToken cancellationToken)
    {
        if (!await AnyAsync(database, $"SELECT 1 AS \"Value\" FROM pg_roles WHERE rolname = {AppUser}", cancellationToken))
            await ExecuteAsync(database, $"CREATE ROLE {AppUser} WITH LOGIN", cancellationToken);
        await ExecuteAsync(database, $"GRANT USAGE ON SCHEMA {PounceContext.Schema} TO {AppUser}", cancellationToken);
        // Covers only the tables that exist now, so it runs after every migration.
        await ExecuteAsync(database, $"GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA {PounceContext.Schema} TO {AppUser}", cancellationToken);
    }

    // Only real DSQL has these commands, so automated tests can't cover them.
    [ExcludeFromCodeCoverage]
    private async Task LinkAsync(PounceContext database, IReadOnlyCollection<string> awsRoles, CancellationToken cancellationToken)
    {
        var linked = await database.Database.SqlQuery<string>(
            $"SELECT arn::text AS \"Value\" FROM sys.iam_pg_role_mappings WHERE pg_role_name = {AppUser}").ToListAsync(cancellationToken);
        var missing = awsRoles.Except(linked).ToList();
        foreach (var role in missing) await ExecuteAsync(database, $"AWS IAM GRANT {AppUser} TO '{role}'", cancellationToken);
        logger.LogInformation("Linked {Count} more AWS roles to {User}", missing.Count, AppUser);
    }

    private static async Task<bool> AnyAsync(PounceContext database, FormattableString query, CancellationToken cancellationToken) =>
        (await database.Database.SqlQuery<int>(query).ToListAsync(cancellationToken)).Count > 0;

    /// <summary>These commands can't take parameters. Everything in them is a constant or has been checked.</summary>
    private static Task ExecuteAsync(PounceContext database, string command, CancellationToken cancellationToken) =>
        database.Database.ExecuteSqlRawAsync(command, cancellationToken);

    [GeneratedRegex(@"^arn:aws:iam::\d{12}:role/[\w+=,.@/-]+\z", RegexOptions.ECMAScript)]
    private static partial Regex AwsRole();
}
