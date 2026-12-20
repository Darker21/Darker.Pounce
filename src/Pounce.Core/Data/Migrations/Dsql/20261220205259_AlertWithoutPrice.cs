using Microsoft.EntityFrameworkCore.Migrations;

namespace Pounce.Core.Data.Migrations.Dsql;

/// <summary>Written by hand. See <see cref="InitialTables"/> for the rules.</summary>
public partial class AlertWithoutPrice : Migration
{
    // Only some alerts have these now. The app before this one always fills them in, so it still works.
    private static readonly string[] Optional = ["owner_id", "watch_id", "listing_id", "price"];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        foreach (var column in Optional)
            migrationBuilder.Sql($"ALTER TABLE pounce.alert ALTER COLUMN {column} DROP NOT NULL", suppressTransaction: true);
        migrationBuilder.Sql("ALTER TABLE pounce.alert ADD COLUMN IF NOT EXISTS source text", suppressTransaction: true);
    }

    // DSQL can't make a column required again, so going back leaves them optional. The older app still works with that.
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("ALTER TABLE pounce.alert DROP COLUMN IF EXISTS source", suppressTransaction: true);
}
