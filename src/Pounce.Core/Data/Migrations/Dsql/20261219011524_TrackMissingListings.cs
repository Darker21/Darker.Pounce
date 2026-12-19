using Microsoft.EntityFrameworkCore.Migrations;

namespace Pounce.Core.Data.Migrations.Dsql;

/// <summary>Written by hand. See <see cref="InitialTables"/> for the rules.</summary>
public partial class TrackMissingListings : Migration
{
    private static readonly string[] Columns = ["last_found_at", "not_found_since"];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        foreach (var column in Columns)
            migrationBuilder.Sql($"ALTER TABLE pounce.listing ADD COLUMN IF NOT EXISTS {column} timestamptz", suppressTransaction: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        foreach (var column in Columns)
            migrationBuilder.Sql($"ALTER TABLE pounce.listing DROP COLUMN IF EXISTS {column}", suppressTransaction: true);
    }
}
