using System.Diagnostics.CodeAnalysis;
using Amazon.AuroraDsql.Npgsql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Pounce.Core.Data;

public interface IPounceDatabase
{
    /// <summary>Gives you a new context. Dispose of it when you've finished.</summary>
    Task<PounceContext> ConnectAsync(CancellationToken cancellationToken);
}

public static class PounceDatabase
{
    /// <summary>
    /// Uses DSQL if <c>Database:Host</c> is set, as it is on AWS, or PostgreSQL if <c>ConnectionStrings:Pounce</c> is.
    /// Nothing connects until it's needed. On DSQL, <c>Database:User</c> is only for <see cref="DatabaseSetup"/>, which signs in as <c>admin</c>.
    /// </summary>
    public static IServiceCollection AddPounceDatabase(this IServiceCollection services, IConfiguration configuration) =>
        services.AddSingleton<IPounceDatabase>(_ =>
            configuration["Database:Host"] is { Length: > 0 } host ? new DsqlDatabase(host, configuration["Database:User"] ?? DatabaseSetup.AppUser)
            : configuration.GetConnectionString("Pounce") is { Length: > 0 } connection ? new PostgresDatabase(connection)
            : new MissingDatabase());

    /// <summary>Lets everything that doesn't need a database run without one.</summary>
    private sealed class MissingDatabase : IPounceDatabase
    {
        public Task<PounceContext> ConnectAsync(CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Set Database:Host or ConnectionStrings:Pounce");
    }
}

public sealed class PostgresDatabase(string connection) : IPounceDatabase
{
    public Task<PounceContext> ConnectAsync(CancellationToken cancellationToken) =>
        Task.FromResult<PounceContext>(new PostgresContext(PostgresContext.Options(connection)));
}

// It signs in to AWS, so automated tests can't cover it.
[ExcludeFromCodeCoverage]
public sealed class DsqlDatabase(string host, string user) : IPounceDatabase, IAsyncDisposable
{
    private readonly SemaphoreSlim _once = new(1);
    private DsqlDataSource? _source;

    public async Task<PounceContext> ConnectAsync(CancellationToken cancellationToken)
    {
        await _once.WaitAsync(cancellationToken);
        try
        {
            _source ??= await DsqlDataSource.CreateAsync(new DsqlConfig { Host = host, User = user });
        }
        finally
        {
            _once.Release();
        }
        return new DsqlContext(DsqlContext.Options(_source.CreateConnection()));
    }

    public async ValueTask DisposeAsync()
    {
        if (_source is not null) await _source.DisposeAsync();
        _once.Dispose();
    }
}
