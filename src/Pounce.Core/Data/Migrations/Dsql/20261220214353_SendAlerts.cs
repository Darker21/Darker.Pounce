using Microsoft.EntityFrameworkCore.Migrations;

namespace Pounce.Core.Data.Migrations.Dsql;

/// <summary>Written by hand. See <see cref="InitialTables"/> for the rules.</summary>
public partial class SendAlerts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        Run("""
            CREATE TABLE IF NOT EXISTS pounce.notification_destination (
                id uuid NOT NULL,
                owner_id uuid NOT NULL,
                type text NOT NULL,
                name text NOT NULL,
                settings text,
                is_default boolean NOT NULL,
                enabled boolean NOT NULL,
                created_at timestamptz NOT NULL,
                CONSTRAINT pk_notification_destination PRIMARY KEY (id))
            """);
        Run("""
            CREATE TABLE IF NOT EXISTS pounce.notification_delivery (
                id uuid NOT NULL,
                owner_id uuid NOT NULL,
                alert_id uuid NOT NULL,
                destination_id uuid NOT NULL,
                status text NOT NULL,
                attempts integer NOT NULL,
                sent_at timestamptz,
                CONSTRAINT pk_notification_delivery PRIMARY KEY (id),
                CONSTRAINT ix_notification_delivery_alert_id_destination_id UNIQUE (alert_id, destination_id))
            """);
        Run("CREATE INDEX ASYNC IF NOT EXISTS ix_notification_destination_owner_id ON pounce.notification_destination (owner_id)");
        Run("CREATE INDEX ASYNC IF NOT EXISTS ix_notification_delivery_status ON pounce.notification_delivery (status)");

        void Run(string sql) => migrationBuilder.Sql(sql, suppressTransaction: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP TABLE IF EXISTS pounce.notification_delivery", suppressTransaction: true);
        migrationBuilder.Sql("DROP TABLE IF EXISTS pounce.notification_destination", suppressTransaction: true);
    }
}
