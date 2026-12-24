using Microsoft.EntityFrameworkCore.Migrations;

namespace Pounce.Core.Data.Migrations.Dsql;

/// <summary>Written by hand. See <see cref="InitialTables"/> for the rules. The older app ignores all of this.</summary>
public partial class ChangeBudget : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS pounce.budget (
                scope text NOT NULL,
                limit_gbp numeric(12,2) NOT NULL,
                previous_limit_gbp numeric(12,2),
                limit_starts_at timestamp with time zone,
                paused boolean NOT NULL,
                CONSTRAINT pk_budget PRIMARY KEY (scope))
            """, suppressTransaction: true);
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS pounce.budget_change (
                id uuid NOT NULL,
                scope text NOT NULL,
                changed_by uuid NOT NULL,
                changed_at timestamp with time zone NOT NULL,
                old_limit_gbp numeric(12,2) NOT NULL,
                new_limit_gbp numeric(12,2) NOT NULL,
                was_paused boolean NOT NULL,
                is_paused boolean NOT NULL,
                undo_of uuid,
                CONSTRAINT pk_budget_change PRIMARY KEY (id))
            """, suppressTransaction: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        foreach (var table in new[] { "budget_change", "budget" })
            migrationBuilder.Sql($"DROP TABLE IF EXISTS pounce.{table}", suppressTransaction: true);
    }
}
