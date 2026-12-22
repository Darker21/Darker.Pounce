using Microsoft.EntityFrameworkCore.Migrations;

namespace Pounce.Core.Data.Migrations.Dsql;

/// <summary>Written by hand. See <see cref="InitialTables"/> for the rules. The older app ignores all of this.</summary>
public partial class FailingChecks : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("ALTER TABLE pounce.listing ADD COLUMN IF NOT EXISTS failing_since timestamp with time zone", suppressTransaction: true);
        migrationBuilder.Sql("ALTER TABLE pounce.listing ADD COLUMN IF NOT EXISTS drop_due_at timestamp with time zone", suppressTransaction: true);
        migrationBuilder.Sql("ALTER TABLE pounce.alert ADD COLUMN IF NOT EXISTS forwarded_at timestamp with time zone", suppressTransaction: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("ALTER TABLE pounce.listing DROP COLUMN IF EXISTS failing_since", suppressTransaction: true);
        migrationBuilder.Sql("ALTER TABLE pounce.listing DROP COLUMN IF EXISTS drop_due_at", suppressTransaction: true);
        migrationBuilder.Sql("ALTER TABLE pounce.alert DROP COLUMN IF EXISTS forwarded_at", suppressTransaction: true);
    }
}
