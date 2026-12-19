using Microsoft.EntityFrameworkCore.Migrations;

namespace Pounce.Core.Data.Migrations.Dsql;

/// <summary>Written by hand. See <see cref="InitialTables"/> for the rules.</summary>
public partial class TrackUsage : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS pounce.source_usage (
                source text NOT NULL,
                period_start date NOT NULL,
                requests integer NOT NULL,
                CONSTRAINT pk_source_usage PRIMARY KEY (source, period_start))
            """, suppressTransaction: true);
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS pounce.budget_usage (
                scope text NOT NULL,
                month date NOT NULL,
                spent_gbp numeric(12,4) NOT NULL,
                CONSTRAINT pk_budget_usage PRIMARY KEY (scope, month))
            """, suppressTransaction: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        foreach (var table in new[] { "budget_usage", "source_usage" })
            migrationBuilder.Sql($"DROP TABLE IF EXISTS pounce.{table}", suppressTransaction: true);
    }
}
