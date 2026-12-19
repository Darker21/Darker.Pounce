using Microsoft.EntityFrameworkCore.Migrations;

namespace Pounce.Core.Data.Migrations.Dsql;

/// <summary>Written by hand. See <see cref="InitialTables"/> for the rules.</summary>
public partial class TrackSpending : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS pounce.budget_usage (
                scope text NOT NULL,
                month date NOT NULL,
                spent_gbp numeric(12,4) NOT NULL,
                CONSTRAINT pk_budget_usage PRIMARY KEY (scope, month))
            """, suppressTransaction: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE IF EXISTS pounce.budget_usage", suppressTransaction: true);
}
