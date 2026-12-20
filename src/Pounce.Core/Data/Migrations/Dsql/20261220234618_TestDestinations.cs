using Microsoft.EntityFrameworkCore.Migrations;

namespace Pounce.Core.Data.Migrations.Dsql;

/// <summary>Written by hand. See <see cref="InitialTables"/> for the rules. The older app ignores the new column.</summary>
public partial class TestDestinations : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("ALTER TABLE pounce.notification_destination ADD COLUMN IF NOT EXISTS tested_at timestamp with time zone", suppressTransaction: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("ALTER TABLE pounce.notification_destination DROP COLUMN IF EXISTS tested_at", suppressTransaction: true);
}
