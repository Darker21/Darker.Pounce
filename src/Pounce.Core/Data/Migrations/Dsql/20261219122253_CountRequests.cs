using Microsoft.EntityFrameworkCore.Migrations;

namespace Pounce.Core.Data.Migrations.Dsql;

/// <summary>Written by hand. See <see cref="InitialTables"/> for the rules.</summary>
public partial class CountRequests : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS pounce.source_usage (
                source text NOT NULL,
                month date NOT NULL,
                requests integer NOT NULL,
                CONSTRAINT pk_source_usage PRIMARY KEY (source, month))
            """, suppressTransaction: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE IF EXISTS pounce.source_usage", suppressTransaction: true);
}
