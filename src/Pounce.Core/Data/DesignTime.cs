using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore.Design;
using Npgsql;

namespace Pounce.Core.Data;

// Only "dotnet ef" uses these. Adding a migration doesn't connect. Updating a local database does.
[ExcludeFromCodeCoverage]
internal sealed class PostgresDesignTime : IDesignTimeDbContextFactory<PostgresContext>
{
    public PostgresContext CreateDbContext(string[] args) => new(PostgresContext.Options(
        Environment.GetEnvironmentVariable("ConnectionStrings__Pounce") ?? "Host=localhost"));
}

[ExcludeFromCodeCoverage]
internal sealed class DsqlDesignTime : IDesignTimeDbContextFactory<DsqlContext>
{
    public DsqlContext CreateDbContext(string[] args) => new(DsqlContext.Options(new NpgsqlConnection("Host=localhost")));
}
