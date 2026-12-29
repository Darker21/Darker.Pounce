using Microsoft.EntityFrameworkCore.Migrations;

namespace Pounce.Core.Data.Migrations.Dsql;

/// <summary>
/// Canopy's billing month started again on 24 December 2026, with 100 new free requests. Exactly 100 had been made by
/// then, so this carries over the rest. Without it, Pounce would think free ones were left that Canopy has counted.
/// Only the live database has these, so PostgreSQL has no copy of this.
/// </summary>
public partial class CanopyBillingDay : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        INSERT INTO pounce.source_usage (source, period_start, requests)
        SELECT source, DATE '2026-12-24', requests - 100 FROM pounce.source_usage
        WHERE source = 'canopy' AND period_start = DATE '2026-12-01' AND requests > 100
        ON CONFLICT (source, period_start) DO NOTHING
        """, suppressTransaction: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DELETE FROM pounce.source_usage WHERE source = 'canopy' AND period_start = DATE '2026-12-24'", suppressTransaction: true);
}
