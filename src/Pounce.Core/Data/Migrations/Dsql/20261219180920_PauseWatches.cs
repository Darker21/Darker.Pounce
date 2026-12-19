using Microsoft.EntityFrameworkCore.Migrations;

namespace Pounce.Core.Data.Migrations.Dsql;

/// <summary>Written by hand. See <see cref="InitialTables"/> for the rules.</summary>
public partial class PauseWatches : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS pounce.watch_pause (
                owner_id uuid NOT NULL,
                watch_id uuid NOT NULL,
                paused_at timestamptz NOT NULL,
                resumed_at timestamptz NOT NULL,
                CONSTRAINT pk_watch_pause PRIMARY KEY (watch_id, paused_at))
            """, suppressTransaction: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE IF EXISTS pounce.watch_pause", suppressTransaction: true);
}
