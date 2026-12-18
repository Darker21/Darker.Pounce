using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DatabaseSpike.Migrations.Dsql
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        // Written by hand: DSQL allows one schema change per transaction, so each statement runs on its own
        // and is safe to run again if a later one fails.
        private static void Run(MigrationBuilder b, string sql)
        {
#if ADAPTER
            // The adapter adds IF NOT EXISTS to indexes itself, and writes it twice if it's already there.
            sql = sql.Replace("INDEX ASYNC IF NOT EXISTS", "INDEX ASYNC");
#endif
            b.Sql(sql, suppressTransaction: true);
        }

        protected override void Up(MigrationBuilder migrationBuilder)
        {
            Run(migrationBuilder, """
                CREATE TABLE IF NOT EXISTS product_watch (
                    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
                    owner_id uuid NOT NULL,
                    name text NOT NULL,
                    target_price numeric(12,2) NOT NULL,
                    status integer NOT NULL,
                    expires_at timestamptz NOT NULL)
                """);
            Run(migrationBuilder, """
                CREATE TABLE IF NOT EXISTS listing (
                    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
                    source text NOT NULL,
                    shop text NOT NULL,
                    external_id text NOT NULL,
                    last_checked_at timestamptz,
                    CONSTRAINT uq_listing_source_shop_external_id UNIQUE (source, shop, external_id))
                """);
            Run(migrationBuilder, """
                CREATE TABLE IF NOT EXISTS watch_listing (
                    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
                    owner_id uuid NOT NULL,
                    product_watch_id uuid NOT NULL REFERENCES product_watch (id) ON DELETE CASCADE,
                    listing_id uuid NOT NULL REFERENCES listing (id) ON DELETE RESTRICT,
                    CONSTRAINT uq_watch_listing_owner_id_listing_id UNIQUE (owner_id, listing_id))
                """);
            Run(migrationBuilder, """
                CREATE TABLE IF NOT EXISTS price_point (
                    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
                    listing_id uuid NOT NULL REFERENCES listing (id) ON DELETE RESTRICT,
                    checked_at timestamptz NOT NULL,
                    price numeric(12,2) NOT NULL,
                    delivery numeric(12,2),
                    in_stock boolean NOT NULL,
                    condition text NOT NULL)
                """);
            Run(migrationBuilder, """
                CREATE INDEX ASYNC IF NOT EXISTS ix_watch_listing_product_watch_id ON watch_listing (product_watch_id)
                """);
            Run(migrationBuilder, """
                CREATE INDEX ASYNC IF NOT EXISTS ix_watch_listing_listing_id ON watch_listing (listing_id)
                """);
            Run(migrationBuilder, """
                CREATE INDEX ASYNC IF NOT EXISTS ix_price_point_listing_id ON price_point (listing_id)
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            Run(migrationBuilder, """
                DROP TABLE IF EXISTS price_point
                """);
            Run(migrationBuilder, """
                DROP TABLE IF EXISTS watch_listing
                """);
            Run(migrationBuilder, """
                DROP TABLE IF EXISTS listing
                """);
            Run(migrationBuilder, """
                DROP TABLE IF EXISTS product_watch
                """);
        }
    }
}
