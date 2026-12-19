using Microsoft.EntityFrameworkCore.Migrations;

namespace Pounce.Core.Data.Migrations.Dsql;

/// <summary>Written by hand. See <see cref="InitialTables"/> for the rules.</summary>
public partial class AddWatches : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        Run("""
            CREATE TABLE IF NOT EXISTS pounce."user" (
                id uuid NOT NULL,
                login_id text NOT NULL,
                CONSTRAINT pk_user PRIMARY KEY (id),
                CONSTRAINT ix_user_login_id UNIQUE (login_id))
            """);
        Run("""
            CREATE TABLE IF NOT EXISTS pounce.product_watch (
                id uuid NOT NULL,
                owner_id uuid NOT NULL,
                name text NOT NULL,
                target_price numeric(12,2) NOT NULL,
                created_at timestamptz NOT NULL,
                expires_at timestamptz NOT NULL,
                CONSTRAINT pk_product_watch PRIMARY KEY (id),
                CONSTRAINT fk_product_watch_user_owner_id FOREIGN KEY (owner_id) REFERENCES pounce."user" (id) ON DELETE RESTRICT)
            """);
        Run("""
            CREATE TABLE IF NOT EXISTS pounce.watch_request (
                owner_id uuid NOT NULL,
                request_id uuid NOT NULL,
                created_at timestamptz NOT NULL,
                CONSTRAINT pk_watch_request PRIMARY KEY (owner_id, request_id),
                CONSTRAINT fk_watch_request_user_owner_id FOREIGN KEY (owner_id) REFERENCES pounce."user" (id) ON DELETE RESTRICT)
            """);
        Run("""
            CREATE TABLE IF NOT EXISTS pounce.watch_listing (
                owner_id uuid NOT NULL,
                listing_id uuid NOT NULL,
                watch_id uuid NOT NULL,
                pack_size integer NOT NULL,
                CONSTRAINT pk_watch_listing PRIMARY KEY (owner_id, listing_id),
                CONSTRAINT fk_watch_listing_listing_listing_id FOREIGN KEY (listing_id) REFERENCES pounce.listing (id) ON DELETE RESTRICT,
                CONSTRAINT fk_watch_listing_product_watch_watch_id FOREIGN KEY (watch_id) REFERENCES pounce.product_watch (id) ON DELETE RESTRICT,
                CONSTRAINT fk_watch_listing_user_owner_id FOREIGN KEY (owner_id) REFERENCES pounce."user" (id) ON DELETE RESTRICT)
            """);
        Run("CREATE INDEX ASYNC IF NOT EXISTS ix_product_watch_owner_id ON pounce.product_watch (owner_id)");
        Run("CREATE INDEX ASYNC IF NOT EXISTS ix_watch_listing_listing_id ON pounce.watch_listing (listing_id)");
        Run("CREATE INDEX ASYNC IF NOT EXISTS ix_watch_listing_watch_id ON pounce.watch_listing (watch_id)");

        void Run(string sql) => migrationBuilder.Sql(sql, suppressTransaction: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        foreach (var table in new[] { "watch_listing", "watch_request", "product_watch", "\"user\"" })
            migrationBuilder.Sql($"DROP TABLE IF EXISTS pounce.{table}", suppressTransaction: true);
    }
}
