using Microsoft.EntityFrameworkCore.Migrations;

namespace Pounce.Core.Data.Migrations.Dsql;

/// <summary>Written by hand. See <see cref="InitialTables"/> for the rules. The older app ignores the new column.</summary>
public partial class DisconnectDiscord : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("ALTER TABLE pounce.notification_destination ADD COLUMN IF NOT EXISTS disconnected_at timestamp with time zone", suppressTransaction: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("ALTER TABLE pounce.notification_destination DROP COLUMN IF EXISTS disconnected_at", suppressTransaction: true);
}
