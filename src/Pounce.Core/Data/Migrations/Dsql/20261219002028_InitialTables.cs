using Microsoft.EntityFrameworkCore.Migrations;

namespace Pounce.Core.Data.Migrations.Dsql;

/// <summary>
/// Written by hand. DSQL allows one schema change per transaction, so each statement runs on its own.
/// Each must be safe to run again, in case a later one fails.
/// </summary>
public partial class InitialTables : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        Run("CREATE SCHEMA IF NOT EXISTS pounce");
        Run("""
            CREATE TABLE IF NOT EXISTS pounce.shop (
                id uuid NOT NULL,
                name text NOT NULL,
                source text NOT NULL,
                external_id text NOT NULL,
                enabled boolean NOT NULL,
                CONSTRAINT pk_shop PRIMARY KEY (id),
                CONSTRAINT ix_shop_source_external_id UNIQUE (source, external_id))
            """);
        Run("""
            CREATE TABLE IF NOT EXISTS pounce.listing (
                id uuid NOT NULL,
                shop_id uuid NOT NULL,
                source text NOT NULL,
                external_id text NOT NULL,
                barcode text,
                part_number text,
                next_check_at timestamptz,
                last_checked_at timestamptz,
                CONSTRAINT pk_listing PRIMARY KEY (id),
                CONSTRAINT fk_listing_shop_shop_id FOREIGN KEY (shop_id) REFERENCES pounce.shop (id) ON DELETE RESTRICT,
                CONSTRAINT ix_listing_source_shop_id_external_id UNIQUE (source, shop_id, external_id))
            """);
        Run("""
            CREATE TABLE IF NOT EXISTS pounce.price_point (
                id uuid NOT NULL,
                listing_id uuid NOT NULL,
                checked_at timestamptz NOT NULL,
                price numeric(12,2) NOT NULL,
                currency text NOT NULL,
                delivery numeric(12,2),
                in_stock boolean,
                condition text NOT NULL,
                seller text,
                CONSTRAINT pk_price_point PRIMARY KEY (id),
                CONSTRAINT fk_price_point_listing_listing_id FOREIGN KEY (listing_id) REFERENCES pounce.listing (id) ON DELETE RESTRICT)
            """);
        Run("CREATE INDEX ASYNC IF NOT EXISTS ix_listing_next_check_at ON pounce.listing (next_check_at)");
        Run("CREATE INDEX ASYNC IF NOT EXISTS ix_listing_shop_id ON pounce.listing (shop_id)");
        Run("CREATE INDEX ASYNC IF NOT EXISTS ix_price_point_listing_id_checked_at ON pounce.price_point (listing_id, checked_at)");

        void Run(string sql) => migrationBuilder.Sql(sql, suppressTransaction: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        foreach (var table in new[] { "price_point", "listing", "shop" })
            migrationBuilder.Sql($"DROP TABLE IF EXISTS pounce.{table}", suppressTransaction: true);
    }
}
