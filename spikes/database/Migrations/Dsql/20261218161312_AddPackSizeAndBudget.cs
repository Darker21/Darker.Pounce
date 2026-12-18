using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DatabaseSpike.Migrations.Dsql
{
    /// <inheritdoc />
    public partial class AddPackSizeAndBudget : Migration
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
                ALTER TABLE watch_listing ADD COLUMN IF NOT EXISTS pack_size integer
                """);
            Run(migrationBuilder, """
                ALTER TABLE watch_listing ALTER COLUMN pack_size SET DEFAULT 1
                """);
            Run(migrationBuilder, """
                UPDATE watch_listing SET pack_size = 1 WHERE pack_size IS NULL
                """);
            Run(migrationBuilder, """
                ALTER TABLE watch_listing DROP CONSTRAINT IF EXISTS ck_watch_listing_pack_size
                """);
            Run(migrationBuilder, """
                ALTER TABLE watch_listing ADD CONSTRAINT ck_watch_listing_pack_size CHECK (pack_size IS NOT NULL) NOT VALID
                """);
            Run(migrationBuilder, """
                ALTER TABLE ASYNC watch_listing VALIDATE CONSTRAINT ck_watch_listing_pack_size
                """);
            Run(migrationBuilder, """
                CREATE TABLE IF NOT EXISTS budget_usage (
                    scope text NOT NULL,
                    month date NOT NULL,
                    limit_gbp numeric(12,4) NOT NULL,
                    spent_gbp numeric(12,4) NOT NULL,
                    PRIMARY KEY (scope, month))
                """);
            Run(migrationBuilder, """
                CREATE INDEX ASYNC IF NOT EXISTS ix_price_point_listing_id_checked_at ON price_point (listing_id, checked_at)
                """);
            Run(migrationBuilder, """
                DROP INDEX IF EXISTS ix_price_point_listing_id
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            Run(migrationBuilder, """
                CREATE INDEX ASYNC IF NOT EXISTS ix_price_point_listing_id ON price_point (listing_id)
                """);
            Run(migrationBuilder, """
                DROP INDEX IF EXISTS ix_price_point_listing_id_checked_at
                """);
            Run(migrationBuilder, """
                DROP TABLE IF EXISTS budget_usage
                """);
            Run(migrationBuilder, """
                ALTER TABLE watch_listing DROP COLUMN IF EXISTS pack_size
                """);
        }
    }
}
