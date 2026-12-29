using Microsoft.EntityFrameworkCore.Migrations;

namespace Pounce.Core.Data.Migrations.Dsql;

/// <summary>Written by hand. See <see cref="InitialTables"/> for the rules. The older app ignores the new table.</summary>
public partial class AddBrowsers : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        Run("""
            CREATE TABLE IF NOT EXISTS pounce.notification_browser (
                id uuid NOT NULL,
                owner_id uuid NOT NULL,
                name text NOT NULL,
                settings text NOT NULL,
                created_at timestamp with time zone NOT NULL,
                removed_at timestamp with time zone,
                CONSTRAINT pk_notification_browser PRIMARY KEY (id))
            """);
        Run("CREATE INDEX ASYNC IF NOT EXISTS ix_notification_browser_owner_id ON pounce.notification_browser (owner_id)");

        void Run(string sql) => migrationBuilder.Sql(sql, suppressTransaction: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE IF EXISTS pounce.notification_browser", suppressTransaction: true);
}
