using Microsoft.EntityFrameworkCore.Migrations;

namespace Pounce.Core.Data.Migrations.Dsql;

/// <summary>Written by hand. See <see cref="InitialTables"/> for the rules.</summary>
public partial class SaveAlerts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS pounce.alert (
                id uuid NOT NULL,
                owner_id uuid NOT NULL,
                type text NOT NULL,
                watch_id uuid NOT NULL,
                listing_id uuid NOT NULL,
                price numeric(12,2) NOT NULL,
                includes_delivery boolean NOT NULL,
                created_at timestamptz NOT NULL,
                read_at timestamptz,
                CONSTRAINT pk_alert PRIMARY KEY (id))
            """, suppressTransaction: true);
        migrationBuilder.Sql("CREATE INDEX ASYNC IF NOT EXISTS ix_alert_owner_id_created_at ON pounce.alert (owner_id, created_at)", suppressTransaction: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE IF EXISTS pounce.alert", suppressTransaction: true);
}
