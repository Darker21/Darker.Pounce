using Microsoft.EntityFrameworkCore.Migrations;

namespace Pounce.Core.Data.Migrations.Dsql;

/// <summary>Written by hand. See <see cref="InitialTables"/> for the rules. The older app ignores all of this.</summary>
public partial class ChooseDestinations : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        Run("""
            CREATE TABLE IF NOT EXISTS pounce.watch_destination (
                watch_id uuid NOT NULL,
                destination_id uuid NOT NULL,
                owner_id uuid NOT NULL,
                CONSTRAINT pk_watch_destination PRIMARY KEY (watch_id, destination_id))
            """);
        Run("ALTER TABLE pounce.product_watch ADD COLUMN IF NOT EXISTS own_destinations boolean");
        Run("ALTER TABLE pounce.alert ADD COLUMN IF NOT EXISTS routed_at timestamp with time zone");

        void Run(string sql) => migrationBuilder.Sql(sql, suppressTransaction: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("ALTER TABLE pounce.alert DROP COLUMN IF EXISTS routed_at", suppressTransaction: true);
        migrationBuilder.Sql("ALTER TABLE pounce.product_watch DROP COLUMN IF EXISTS own_destinations", suppressTransaction: true);
        migrationBuilder.Sql("DROP TABLE IF EXISTS pounce.watch_destination", suppressTransaction: true);
    }
}
